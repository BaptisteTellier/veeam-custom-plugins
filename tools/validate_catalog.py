#!/usr/bin/env python3
"""Validates catalog/plugins.json, the list of plugins Plugin Manager offers.

    python3 tools/validate_catalog.py                     # structure only (offline), including unique ports
    python3 tools/validate_catalog.py --check-releases    # also: each repository has a release with a .nupkg
    python3 tools/validate_catalog.py --check-packages    # also: download each latest package and check what it contains,
                                                          # and look for signing keys anyone could open

Set GITHUB_TOKEN to raise GitHub's API rate limit, and to check plugins in private repositories. Uses only the Python
standard library; --check-packages also runs the openssl command to read each package's signing certificate and to
try the key files (.p12, .pfx) it finds in a plugin's repository, releases and package with well-known passwords.
The rules match CatalogParser.cs and PackageDownloader.cs, so an entry that passes here is one Plugin Manager can install.
"""

import argparse
import fnmatch
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import urllib.error
import urllib.parse
import urllib.request
import uuid
import xml.etree.ElementTree as ET
import zipfile

SCHEMA_VERSION = 1
REQUIRED = ("pluginId", "packageId", "name", "description", "author", "repository")
# Lists: required, but not strings.
REQUIRED_LISTS = ("signingCertificates",)
OPTIONAL = ("assetPattern", "homepage", "minVspcVersion", "tags")
REPOSITORY = re.compile(r"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$")
PACKAGE_ID = re.compile(r"^[A-Za-z0-9_.-]{1,100}$")
PLUGIN_ID = re.compile(r"^[0-9a-f]{32}$")
VSPC_VERSION = re.compile(r"^[0-9]+(\.[0-9]+){0,3}$")
TAG = re.compile(r"^[a-z0-9-]{1,30}$")
FINGERPRINT = re.compile(r"^[0-9A-F]{64}$")
NUGET_VERSION = re.compile(r"^[vV]?\d+(\.\d+){0,3}(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$")
MANIFEST_PATH = "content/any/any/plugin.manifest.xml"
MAX_PACKAGE_BYTES = 200 * 1024 * 1024
# create_sign_certificate.ps1, which plugin projects copy, makes a certificate with this subject and exports it with
# the password build.sh falls back to. Anyone can repeat that, so packages signed with it prove nothing.
TEST_CERTIFICATE_SUBJECT = re.compile(r"NuGet Test Developer|testing purposes", re.IGNORECASE)
KEY_FILE = re.compile(r"\.(p12|pfx)$", re.IGNORECASE)
# Tried on every key file found: the defaults of create_sign_certificate.ps1 and build.sh, and no password.
WELL_KNOWN_PASSWORDS = ("CertificatePassword123", "", "password")
MAX_KEY_FILE_BYTES = 1024 * 1024
# Scripts that create or use the signing certificate. A password one of them sets is public once the repository is,
# so it is tried on every key file too.
PASSWORD_SCRIPTS = ("create_sign_certificate.ps1", "create_sign_certificate.sh", "build.sh", "build.bat", "build.cmd",
                    "build.ps1")
MAX_SCRIPT_BYTES = 256 * 1024
# A literal value, not a variable ($X, ${X}, %X%).
_LITERAL = r"""([^"'\s}$%]+)"""
SCRIPT_PASSWORDS = (
    # CERT_PASSWORD="x", CERT_PASSWORD="${CERT_PASSWORD:-x}", set "CERT_PASSWORD=x", $password = "x"
    re.compile(r"""\w*pass(?:word)?\w*\s*=\s*(["']?)(?:\$\{\w+:-)?""" + _LITERAL, re.IGNORECASE),
    # ConvertTo-SecureString -String "x" -AsPlainText
    re.compile(r"""ConvertTo-SecureString\s+(?:-String\s+)?["']([^"'$]+)["']""", re.IGNORECASE),
    # openssl ... -passout pass:x
    re.compile(r"\bpass:" + _LITERAL),
    # dotnet nuget sign --certificate-password x
    re.compile(r"""--certificate-password\s+["']?""" + _LITERAL, re.IGNORECASE),
)


# An unquoted PowerShell command such as $Password = Read-Host: not a literal value.
_CMDLET = re.compile(r"^[A-Za-z]+-[A-Za-z]+$")


def script_passwords(text):
    """The literal passwords a build or certificate script sets."""
    found = set()
    for pattern in SCRIPT_PASSWORDS:
        for m in pattern.finditer(text):
            value, quoted = m.group(m.lastindex), m.lastindex > 1 and m.group(1)
            if not quoted and _CMDLET.match(value):
                continue
            found.add(value)
    return found


def normalize_fingerprint(value):
    """A SHA-256 certificate fingerprint as 64 uppercase hex digits, or None. Matches PackageSignatureVerifier."""
    if not isinstance(value, str):
        return None
    hex_digits = value.replace(":", "").replace(" ", "").strip().upper()
    return hex_digits if FINGERPRINT.match(hex_digits) else None


def check_structure(catalog):
    """Returns (entries, errors). Errors are strings; any error fails validation."""
    errors = []
    if catalog.get("schemaVersion") != SCHEMA_VERSION:
        errors.append(f"schemaVersion must be {SCHEMA_VERSION}")
    plugins = catalog.get("plugins")
    if not isinstance(plugins, list):
        return [], errors + ["'plugins' must be a list"]
    unknown_top = set(catalog) - {"$schema", "schemaVersion", "plugins"}
    if unknown_top:
        errors.append(f"unknown top-level properties: {', '.join(sorted(unknown_top))}")

    ids, packages, names, ports = {}, {}, {}, {}
    for index, entry in enumerate(plugins, 1):
        label = f"#{index} ({entry.get('name', '?')})" if isinstance(entry, dict) else f"#{index}"
        if not isinstance(entry, dict):
            errors.append(f"{label}: must be an object")
            continue
        for key in REQUIRED:
            if not isinstance(entry.get(key), str) or not entry[key].strip():
                errors.append(f"{label}: '{key}' is required")
        port = entry.get("serviceHttpPort")
        if not isinstance(port, int) or isinstance(port, bool) or not 1 <= port <= 65535:
            errors.append(f"{label}: 'serviceHttpPort' is required: the plugin's port from plugin.manifest.xml (1-65535)")
        elif port in ports:
            errors.append(f"{label}: serviceHttpPort {port} is already used by #{ports[port]}; "
                          "VSPC can't run two plugins on one port, so the plugin needs a port of its own")
        else:
            ports[port] = index
        certificates = entry.get("signingCertificates")
        if (not isinstance(certificates, list) or not 1 <= len(certificates) <= 5
                or any(normalize_fingerprint(c) is None for c in certificates)):
            errors.append(f"{label}: 'signingCertificates' is required: 1 to 5 SHA-256 fingerprints (64 hex digits) "
                          "of the certificates the plugin's packages are signed with")
        unknown = set(entry) - set(REQUIRED) - set(REQUIRED_LISTS) - set(OPTIONAL) - {"serviceHttpPort"}
        if unknown:
            errors.append(f"{label}: unknown properties: {', '.join(sorted(unknown))}")

        plugin_id = entry.get("pluginId", "")
        if isinstance(plugin_id, str) and not PLUGIN_ID.match(plugin_id):
            errors.append(f"{label}: pluginId must be 32 lowercase hex digits without dashes (as in plugin.manifest.xml)")
        package_id = entry.get("packageId", "")
        if isinstance(package_id, str):
            if not PACKAGE_ID.match(package_id):
                errors.append(f"{label}: packageId has characters a NuGet package ID can't have")
            if package_id.lower().startswith("veeam"):
                errors.append(f"{label}: packageId must not start with 'Veeam' (VSPC only accepts those if Veeam signed them)")
        repository = entry.get("repository", "")
        if isinstance(repository, str) and not REPOSITORY.match(repository):
            errors.append(f"{label}: repository must be a GitHub repository as owner/name")
        if len(entry.get("name", "")) > 80:
            errors.append(f"{label}: name is longer than 80 characters")
        if len(entry.get("description", "")) > 300:
            errors.append(f"{label}: description is longer than 300 characters")
        if "homepage" in entry and not str(entry["homepage"]).startswith("https://"):
            errors.append(f"{label}: homepage must be an https URL")
        if "minVspcVersion" in entry and not VSPC_VERSION.match(str(entry["minVspcVersion"])):
            errors.append(f"{label}: minVspcVersion must look like 9.1")
        tags = entry.get("tags", [])
        if not isinstance(tags, list) or len(tags) > 10 or any(not isinstance(t, str) or not TAG.match(t) for t in tags):
            errors.append(f"{label}: tags must be up to 10 lowercase words (a-z, 0-9, -)")

        for seen, key in ((ids, "pluginId"), (packages, "packageId"), (names, "name")):
            value = str(entry.get(key, "")).lower()
            if value in seen:
                errors.append(f"{label}: {key} is already used by #{seen[value]}")
            seen[value] = index

    sorted_names = [str(p.get("name", "")).lower() for p in plugins if isinstance(p, dict)]
    if sorted_names != sorted(sorted_names):
        errors.append("plugins must be sorted by name, to keep pull requests easy to review")
    return [p for p in plugins if isinstance(p, dict)], errors


def github(url, accept="application/vnd.github+json"):
    request = urllib.request.Request(url, headers={"User-Agent": "VSPC-Plugin-Manager-catalog-check", "Accept": accept,
                                                   "X-GitHub-Api-Version": "2022-11-28"})
    token = os.environ.get("GITHUB_TOKEN")
    if token and url.startswith("https://api.github.com/"):
        request.add_header("Authorization", f"Bearer {token}")
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read()


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def download_asset(asset):
    """Mirrors PackageDownloader: with GITHUB_TOKEN, assets (also of private repositories) come through the API, and the
    token isn't sent on to the storage host GitHub redirects to."""
    token = os.environ.get("GITHUB_TOKEN")
    if not token or not asset.get("url"):
        return github(asset["browser_download_url"], accept="application/octet-stream")
    request = urllib.request.Request(asset["url"], headers={
        "User-Agent": "VSPC-Plugin-Manager-catalog-check", "Accept": "application/octet-stream",
        "X-GitHub-Api-Version": "2022-11-28", "Authorization": f"Bearer {token}"})
    try:
        with urllib.request.build_opener(_NoRedirect).open(request, timeout=120) as response:
            return response.read()
    except urllib.error.HTTPError as e:
        location = e.headers.get("Location") if e.code in (301, 302, 303, 307, 308) else None
        if not location or not location.startswith("https://"):
            raise
    request = urllib.request.Request(location, headers={"User-Agent": "VSPC-Plugin-Manager-catalog-check",
                                                         "Accept": "application/octet-stream"})
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read()


def select_asset(entry, release):
    """Mirrors ReleaseAssetSelector.cs: returns (asset, version) or None."""
    nupkgs = [a for a in release.get("assets", []) if a["name"].lower().endswith(".nupkg")]
    package_id = entry["packageId"]
    prefix = package_id.lower() + "."

    def version_from_name(name):
        lower = name.lower()
        if lower.startswith(prefix) and lower.endswith(".nupkg") and len(name) > len(prefix) + 6:
            return name[len(prefix):-6]
        return None

    if entry.get("assetPattern"):
        asset = next((a for a in nupkgs if fnmatch.fnmatchcase(a["name"].lower(), entry["assetPattern"].lower())), None)
    else:
        asset = next((a for a in nupkgs if (v := version_from_name(a["name"])) and NUGET_VERSION.match(v)), None)
        if asset is None and len(nupkgs) == 1:
            asset = nupkgs[0]
    if asset is None:
        return None
    version = version_from_name(asset["name"])
    if not version or not NUGET_VERSION.match(version):
        version = release["tag_name"].lstrip("vV")
    return (asset, version) if NUGET_VERSION.match(version) else None


def check_package(entry, asset, version, passwords=WELL_KNOWN_PASSWORDS):
    """Mirrors PackageDownloader.Verify. Returns a list of problems."""
    if asset["size"] > MAX_PACKAGE_BYTES:
        return [f"{asset['name']} is larger than 200 MB"]
    data = download_asset(asset)
    problems = []
    digest = asset.get("digest") or ""
    if digest.startswith("sha256:") and hashlib.sha256(data).hexdigest() != digest[7:].lower():
        problems.append("SHA-256 doesn't match GitHub's digest")
    try:
        archive = zipfile.ZipFile(io.BytesIO(data))
    except zipfile.BadZipFile:
        return problems + ["not a zip archive"]
    names = archive.namelist()
    nuspec = next((n for n in names if "/" not in n and n.lower().endswith(".nuspec")), None)
    if not nuspec:
        return problems + ["no .nuspec"]
    metadata = {el.tag.split("}")[-1]: (el.text or "").strip() for el in ET.fromstring(archive.read(nuspec)).iter()}
    if metadata.get("id", "").lower() != entry["packageId"].lower():
        problems.append(f"nuspec id is {metadata.get('id')}, catalog says {entry['packageId']}")
    if metadata.get("version", "").lstrip("vV") != version.lstrip("vV"):
        problems.append(f"nuspec version is {metadata.get('version')}, release offers {version}")
    manifest = next((n for n in names if n.replace("\\", "/").lower() == MANIFEST_PATH), None)
    if not manifest:
        problems.append(f"no {MANIFEST_PATH}")
    else:
        plugin_id = ET.fromstring(archive.read(manifest)).findtext("pluginId") or ""
        try:
            normalized = uuid.UUID(plugin_id.strip()).hex
        except ValueError:
            normalized = None
        if normalized != entry["pluginId"]:
            problems.append(f"manifest pluginId is {plugin_id}, catalog says {entry['pluginId']}")
        port = (ET.fromstring(archive.read(manifest)).findtext("serviceHttpPort") or "").strip()
        if port != str(entry.get("serviceHttpPort")):
            problems.append(f"manifest serviceHttpPort is {port or 'missing'}, catalog says {entry.get('serviceHttpPort')}")
    if ".signature.p7s" not in names:
        problems.append("package isn't signed")
    else:
        fingerprint, subject, problem = signer_certificate(archive.read(".signature.p7s"))
        allowed = {normalize_fingerprint(c) for c in entry.get("signingCertificates", [])}
        if problem:
            problems.append(problem)
        else:
            if fingerprint not in allowed:
                problems.append(f"package is signed with certificate {fingerprint}, which signingCertificates doesn't list")
            if TEST_CERTIFICATE_SUBJECT.search(subject or ""):
                problems.append(f"package is signed with the test certificate create_sign_certificate.ps1 makes ({subject}); "
                                "sign it with a certificate of your own, protected by a strong password (see docs/PUBLISHING.md)")
    for name in names:
        if KEY_FILE.search(name):
            problem = check_key_file(name, archive.read(name), passwords)
            if problem:
                problems.append(f"the package contains {problem}")
    return problems


def check_key_file(name, data, passwords=WELL_KNOWN_PASSWORDS):
    """Tries the given passwords on a PKCS#12 file. Returns a problem when one of them opens a private key."""
    with tempfile.TemporaryDirectory() as work:
        path = os.path.join(work, "key.p12")
        with open(path, "wb") as f:
            f.write(data)
        for password in passwords:
            # -legacy also reads files that older Windows versions export with RC2 or 3DES.
            for extra in ([], ["-legacy"]):
                try:
                    result = subprocess.run(["openssl", "pkcs12", "-in", path, "-passin", f"pass:{password}",
                                             "-nocerts", "-nodes", *extra], capture_output=True, text=True)
                except FileNotFoundError:
                    return f"{name}, a key file that can't be checked because openssl isn't installed"
                if result.returncode == 0 and "PRIVATE KEY" in result.stdout:
                    if not password:
                        described = "no password"
                    elif password in WELL_KNOWN_PASSWORDS:
                        described = f"the well-known password '{password}'"
                    else:
                        described = "a password set in one of the repository's scripts"
                    return (f"{name}, a private key that opens with {described}: anyone can sign packages with it. "
                            "Remove it, create a new certificate with a strong password and list the new fingerprint")
    return None


def check_published_keys(entry, releases):
    """Looks for key files in the repository's default branch and release assets, and tries the well-known passwords
    and those the repository's scripts set on them. Returns (errors, warnings, passwords tried)."""
    errors, warnings = [], []
    label = entry.get("name", entry.get("repository"))
    repository = entry["repository"]
    files = []
    passwords = list(WELL_KNOWN_PASSWORDS)
    try:
        branch = json.loads(github(f"https://api.github.com/repos/{repository}"))["default_branch"]
        tree = json.loads(github(f"https://api.github.com/repos/{repository}/git/trees/"
                                 f"{urllib.parse.quote(branch, safe='')}?recursive=1"))
        if tree.get("truncated"):
            warnings.append(f"{label}: {repository} has too many files to list, so not all were checked for key files")
        for item in tree.get("tree", []):
            if item.get("type") != "blob":
                continue
            if item["path"].rsplit("/", 1)[-1].lower() in PASSWORD_SCRIPTS and item.get("size", 0) <= MAX_SCRIPT_BYTES:
                url = (f"https://api.github.com/repos/{repository}/contents/{urllib.parse.quote(item['path'])}"
                       f"?ref={urllib.parse.quote(branch, safe='')}")
                text = github(url, accept="application/vnd.github.raw+json").decode("utf-8", "replace")
                found = sorted(script_passwords(text) - set(passwords))
                if found:
                    passwords += found
                    warnings.append(f"{label}: {item['path']} in {repository} sets a certificate password that anyone "
                                    "can read; pass it in from a secret (CERT_PASSWORD) instead")
            if KEY_FILE.search(item["path"]):
                url = (f"https://api.github.com/repos/{repository}/contents/{urllib.parse.quote(item['path'])}"
                       f"?ref={urllib.parse.quote(branch, safe='')}")
                files.append((item["path"], item.get("size", 0),
                              lambda url=url: github(url, accept="application/vnd.github.raw+json")))
    except urllib.error.HTTPError as e:
        errors.append(f"{label}: GitHub returned {e.code} when listing the files of {repository}")
    for release in releases:
        for asset in release.get("assets", []):
            if KEY_FILE.search(asset["name"]):
                files.append((f"{asset['name']} in release {release['tag_name']}", asset.get("size", 0),
                              lambda asset=asset: download_asset(asset)))
    for name, size, read in files:
        if size > MAX_KEY_FILE_BYTES:
            warnings.append(f"{label}: {name} is too large to be checked as a key file")
            continue
        problem = check_key_file(name, read(), passwords)
        if problem:
            errors.append(f"{label}: {repository} publishes {problem}")
        else:
            warnings.append(f"{label}: {repository} publishes {name}. If it holds the signing key, anyone can try "
                            "passwords on it offline; keep key files out of the repository and releases")
    return errors, warnings, passwords


def signer_certificate(signature):
    """(SHA-256 fingerprint, subject, problem) of the certificate that made this CMS signature. Plugin Manager also
    checks that the signature covers the package's contents; this only identifies the signer."""
    with tempfile.TemporaryDirectory() as work:
        p7s, signer = os.path.join(work, "signature.p7s"), os.path.join(work, "signer.pem")
        with open(p7s, "wb") as f:
            f.write(signature)
        try:
            verify = subprocess.run(["openssl", "cms", "-verify", "-noverify", "-binary", "-inform", "DER", "-in", p7s,
                                     "-signer", signer, "-out", os.devnull], capture_output=True, text=True)
        except FileNotFoundError:
            return None, None, "openssl isn't installed, so the signing certificate can't be checked"
        if verify.returncode != 0:
            return None, None, "the package signature isn't valid"
        x509 = subprocess.run(["openssl", "x509", "-in", signer, "-noout", "-fingerprint", "-sha256"],
                              capture_output=True, text=True)
        subject = subprocess.run(["openssl", "x509", "-in", signer, "-noout", "-subject", "-nameopt", "RFC2253"],
                                 capture_output=True, text=True)
        return (normalize_fingerprint(x509.stdout.split("=", 1)[-1].strip()),
                subject.stdout.strip().removeprefix("subject=").strip(), None)


def check_github(entries, download):
    errors, warnings = [], []
    for entry in entries:
        label = entry.get("name", entry.get("repository"))
        try:
            releases = json.loads(github(f"https://api.github.com/repos/{entry['repository']}/releases?per_page=50"))
        except urllib.error.HTTPError as e:
            errors.append(f"{label}: GitHub returned {e.code} for {entry['repository']}")
            continue
        candidates = [(r, select_asset(entry, r)) for r in releases if not r.get("draft")]
        installable = [(r, s) for r, s in candidates if s]
        if not installable:
            errors.append(f"{label}: {entry['repository']} has no release with an installable .nupkg asset")
            continue
        if not any(not r.get("prerelease") for r, _ in installable):
            warnings.append(f"{label}: only pre-releases have a package; they are hidden unless 'Show pre-releases' is on")
        release, (asset, version) = installable[0]
        print(f"  {label}: {len(installable)} installable release(s), newest {version} ({asset['name']})")
        if not asset.get("digest"):
            warnings.append(f"{label}: GitHub has no SHA-256 digest for {asset['name']}")
        if download:
            key_errors, key_warnings, passwords = check_published_keys(entry, releases)
            for problem in check_package(entry, asset, version, passwords):
                errors.append(f"{label} {version}: {problem}")
            errors += key_errors
            warnings += key_warnings
    return errors, warnings


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("catalog", nargs="?", default=os.path.join(os.path.dirname(__file__), "..", "catalog", "plugins.json"))
    parser.add_argument("--check-releases", action="store_true", help="check each repository's GitHub releases")
    parser.add_argument("--check-packages", action="store_true", help="also download and inspect each latest package")
    args = parser.parse_args()

    with open(args.catalog, encoding="utf-8") as f:
        catalog = json.load(f)
    entries, errors = check_structure(catalog)
    warnings = []
    print(f"{len(entries)} plugin(s) in {os.path.normpath(args.catalog)}")
    if not errors and (args.check_releases or args.check_packages):
        more_errors, warnings = check_github(entries, args.check_packages)
        errors += more_errors

    for warning in warnings:
        print(f"warning: {warning}")
    for error in errors:
        print(f"error: {error}")
    if errors:
        sys.exit(1)
    print("Catalog is valid.")


if __name__ == "__main__":
    main()
