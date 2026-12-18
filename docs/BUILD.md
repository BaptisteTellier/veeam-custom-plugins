# Plugin Manager — Build

This document is a deep dive of the Plugin Manager and how it works. For what the plugin does and how to install it, see [USER_GUIDE.md](USER_GUIDE.md). For listing a plugin in the catalog, see [PUBLISHING.md](PUBLISHING.md).

## Access control

Only Portal Administrators can use the plugin. The UI is registered for that role only, and the service checks the role on every request (`PortalAdministratorFilter`), so other users can't open the plugin or call its API. VSPC enforces its own permissions on the REST and UI API calls the browser makes.

API calls are only accepted from the VSPC host itself (`SameHostApiMiddleware`); add addresses to `PluginManager:AllowedRemoteAddresses` if VSPC's web UI runs on another server.

The VSPC UI proxy names the user in an `X-User-Uid` header. Any program on the VSPC server could send that header, so the service doesn't take it on trust: each call must also carry the user's VSPC sign-in token (`Authorization: Bearer`, which the VSPC UI sends), and the service asks VSPC who the token belongs to (`GET /api/v3/users/me`, `VspcSessionVerifier`). The call is refused unless that is the user in `X-User-Uid`. Accepted tokens are remembered for a minute, by their SHA-256 hash. `PluginManager:RequireVspcSession` turns this off; if a call is refused because no token arrived, the log lists the names of the headers VSPC passed on.

## Local data

Settings, the Data Protection keys that encrypt the GitHub token, update-notification state and logs are kept under `%ProgramData%\VspcPluginManager`. On Windows the service limits that folder (and `PluginManager:DataDirectory`, if set elsewhere) to SYSTEM, the Administrators group and the account the plugin runs as, at every start: ProgramData lets every local user read new folders, and the keys are protected with machine-wide DPAPI, which any process on the server can undo. If the permissions can't be set, the service logs a warning and carries on. Each start logs `Restricted access to <folder> to SYSTEM, Administrators and <account>.` for each folder; to check the result, run `icacls "%ProgramData%\VspcPluginManager" /T`, which should list only those three, with no `Users` or `Everyone` entries. Encryption stays at machine scope on purpose: the folder permissions decide who can decrypt the token, so an administrator (or anything running as SYSTEM or the plugin's account) can always recover it. That's why the Settings page recommends a fine-grained, read-only token.

## Package checks

Before the browser uploads a package, the service (`PackageDownloader`) makes sure it is the package the catalog describes:

1. The download URL and every redirect use https and a host in `PluginManager:AllowedDownloadHosts` (`github.com` and `*.githubusercontent.com`).
2. The file is no larger than `PluginManager:MaxPackageMegabytes`.
3. Its SHA-256 matches the digest GitHub publishes for the asset, when there is one.
4. Its `.nuspec` `<id>` is the catalog's `packageId`, and its `<version>` the release's version.
5. Its `content/any/any/plugin.manifest.xml` `<pluginId>` is the catalog's `pluginId`, and its `<serviceHttpPort>` the catalog's `serviceHttpPort`.
6. It has a valid NuGet signature that covers its contents (`PackageSignatureVerifier`, using NuGet's own signature reader), made with a certificate whose SHA-256 fingerprint is in the catalog entry's `signingCertificates`. The certificate chain isn't checked: VSPC accepts self-signed plugin certificates, so the catalog's list is what decides which signer is trusted. Without it, anyone able to publish a release in a plugin's repository could sign a package with any certificate and get it installed. VSPC verifies the signature again on upload.
7. No other program listens on its port (`PortUsage`). VSPC starts each plugin on its manifest's port, so two plugins on one port can't both run and one shows as **Disconnected**. A listener is allowed only if it is Plugin Manager itself or the same plugin's current version (its executable is under `PluginLibrary\deploy\<packageId>\`), as in an update. Otherwise the download is refused with 409, naming the program that holds the port.

The catalog lists each plugin's `serviceHttpPort`, and `tools/validate_catalog.py` rejects two plugins with the same port, so plugins from this catalog can't collide with each other. The check in step 7 also catches plugins installed from elsewhere.

## Connecting to VSPC

The service registers with VSPC's plugin registry over gRPC (`GRPC_PLUGIN_REGISTRY_ADDRESS`, by default `localhost:5017`), then asks it for the endpoint of the Users service. VSPC shows the plugin as **Disconnected** until registration succeeds.

From VSPC 9.4 the registry uses mutual TLS (`GRPC_PLUGIN_REGISTRY_ADDRESS=https://localhost:5017`). At install, VSPC writes certificates into the folder the plugin service runs from (`PluginLibrary\deploy\<package>\<version>\`):

- `vspc_communication.p12`: the certificate (with private key) VSPC issued to this plugin package for talking to VSPC. The plugin must present it.
- `vspc_communication.cer`: the registry's self-signed certificate, `CN=VSPC Plugin gRPC`, which the plugin trusts exactly.

`VspcTls` loads both and builds the handler for every gRPC connection to VSPC: the registry client and each channel opened from a `discoverService` reply. It presents only `vspc_communication.p12`, never `service_communication.p12` or the portal certificate named by `VSPC_CERT_THUMBPRINT`. It accepts a server certificate only if it passes normal validation, is exactly `vspc_communication.cer`, or matches the hash `discoverService` reports; the host name must always match. Without the two files (VSPC before 9.4) it presents nothing and the plain-HTTP registry address works as before. At startup the service logs the registry address, the `VSPC_*` and `GRPC_*` variables it received and a `VSPC TLS:` line for each certificate file.

Registration is skipped in the Development environment, so it can only be proven on a VSPC server. Never ship `*_communication` files in the package: VSPC writes them at install.

To diagnose a plugin that shows as Disconnected, run `tools/diagnose-connection.ps1`, `tools/diagnose-registry-tls.ps1` and `tools/diagnose-plugin-certificate.ps1` in an elevated PowerShell on the VSPC server. They are read-only and save their output to the desktop.

## Catalog

[catalog/plugins.json](../catalog/plugins.json) lists the plugins; [catalog/plugins.schema.json](../catalog/plugins.schema.json) describes its format. The service reads it from `PluginManager:CatalogUrl` (this repository's `main` branch on GitHub), or from the location set on the Settings page, and caches it with each plugin's releases for `PluginManager:CacheMinutes`. [catalog/builtin.json](../catalog/builtin.json), which lists only Plugin Manager itself, is embedded in the service at build time and used, with a warning, when the published catalog can't be read. Keep its Plugin Manager entry the same as the one in `plugins.json`.

Validate the catalog with:

```bash
python3 tools/validate_catalog.py                    # structure only
GITHUB_TOKEN=<token> python3 tools/validate_catalog.py --check-packages   # also download and check each newest package
```

## Project layout

```
catalog/
  plugins.json                 # the plugin catalog
  builtin.json                 # built-in fallback catalog: Plugin Manager only
  plugins.schema.json          # its JSON schema
content/any/any/
  plugin.manifest.xml          # plugin id 435de793e6f949a0874a8d8f11f3b3e1, port 34051
  rest-specification/api.yml   # endpoints the VSPC UI proxy forwards to the service
src/Service/                   # .NET 8 plugin service
  Api/                         # minimal API endpoints + Portal Administrator filter + same-host check
  Catalog/                     # catalog parsing, version ordering, catalog + release cache
  GitHub/                      # GitHub releases client and release asset selection
  Packages/                    # package download (host allow-list) and verification
  Settings/                    # settings store (GitHub token encrypted with Data Protection)
  Vspc/                        # VSPC gRPC TLS handling and Users client
  Manifest/, Registration/     # from the template: manifest parsing, plugin registration
src/UI/                        # React UI (VSPC shared components)
  src/core/helpers/            # plugin service and VSPC API clients, install/update/remove orchestration
  src/views/pages/PluginsPage/ # plugin list, details dialog
  src/views/pages/SettingsPage/
tests/Service.Tests/           # xUnit tests
tools/                         # catalog validator, VSPC connection diagnostics
docs/                          # publishing guide and a release workflow for plugin repositories
.github/workflows/             # CI, catalog validation, release
```

## Configuration (`src/Service/appsettings.json`)

| Key | Default | Description |
|-----|---------|-------------|
| `PluginManager:DataDirectory` | `%ProgramData%\VspcPluginManager\Data` | Settings and Data Protection keys. |
| `PluginManager:CatalogUrl` | this repository's `catalog/plugins.json` on `main` | Catalog location when the Settings page sets none. An https URL or a full path to a file on one of the server's own drives. Network shares (`\\host\share`, mapped network drives) and plain-http addresses are refused, here and on the Settings page: reading a network share makes Windows sign in to that host as the server. |
| `PluginManager:GitHubApiUrl` | `https://api.github.com` | GitHub REST API (GitHub Enterprise Server: `https://<host>/api/v3`). |
| `PluginManager:CacheMinutes` | `15` | How long the catalog and release lists are cached. |
| `PluginManager:MaxReleasesPerPlugin` | `20` | Releases offered per plugin, newest first. |
| `PluginManager:MaxPackageMegabytes` | `200` | Larger packages are refused. |
| `PluginManager:UpdateCheckIntervalHours` | `12` | How often installed plugins are compared with the catalog for update notifications; the first check runs 5 minutes after the service starts. `0` turns notifications off. |
| `PluginManager:AllowedDownloadHosts` | `github.com`, `.githubusercontent.com` | Hosts packages may be downloaded from, including redirects. A leading dot allows subdomains. |
| `PluginManager:RequireVspcSession` | `true` | Checks each API call's VSPC sign-in token with VSPC, so the `X-User-Uid` header can't be forged by other programs on the server. Turn off only if VSPC doesn't pass the token on to plugins. |
| `PluginManager:DisableAuthorizationInDevelopment` | `false` | Skips the role check **only** when `ASPNETCORE_ENVIRONMENT=Development`. |
| `PluginManager:AllowedRemoteAddresses` | `[]` | Extra IP addresses allowed to call `/api/*`, on top of this machine's own addresses. |

Logs are written to `%ProgramData%\VspcPluginManager\Logs`. To use a different root folder (for example on non-Windows dev machines), set `PLUGIN_MANAGER_ROOT`.

## Build

Prerequisites: .NET SDK 10.0.403 or a later 10.0.4xx patch (pinned in `global.json`; the service targets .NET 8), Node.js 22 LTS or later (the workflows use 22; Node.js 20 is out of support), npm 10.5+, and a code-signing certificate saved as `sign.p12`. The certificate is not in git (`.gitignore` excludes `*.p12`, `*.pfx` and `*.key`); everything else the build needs is, including the Veeam UI packages in `npm_packages/`. The first build creates a self-signed certificate if `sign.p12` doesn't exist, and every later build reuses it: the catalog pins the certificate's fingerprint, so sign every release with the same one. To create it on its own, run `create_sign_certificate.ps1` on Windows or `./create_sign_certificate.sh` on macOS/Linux (needs OpenSSL 3.4+). Both refuse to overwrite an existing certificate, ask for a password of at least 12 characters, and print the SHA-256 fingerprint to list in the catalog. VSPC accepts self-signed certificates without importing them on the server. The certificate must be a code-signing end-entity certificate with a critical `basicConstraints` extension set to `CA:FALSE`, which `create_sign_certificate.sh` adds. `dotnet nuget verify` reports any self-signed certificate as untrusted (NU3018), which is expected.

```bash
./build.sh          # or build.bat on Windows; asks for the certificate's password
```

The signed package is written to `./build/PluginManager.<version>.nupkg`. No script holds a password: pass it with `--password <password>` or the `CERT_PASSWORD` environment variable, or type it when asked (it isn't shown). The prompt keeps it out of your shell history. `dotnet nuget sign` only accepts the password as an argument, so it's briefly visible in the server's process list while signing. Set `CERT_PATH` to sign with another certificate; a `CERT_PATH` that doesn't exist is an error rather than a new certificate. The scripts check the password opens the certificate before the build starts.

The package ID (`<id>` in `PluginManager.nuspec`) must not start with `Veeam`: VSPC only accepts such packages if Veeam Software Group GmbH signed them.

## Releasing

1. Raise `<version>` in `PluginManager.nuspec`, and `version` in `src/UI/package.json` and `src/UI/public/page-config.json`.
2. Push a tag `v<version>`. The [Release workflow](../.github/workflows/release.yml) tests, builds and signs the package with the `SIGNING_CERT_BASE64` and `SIGNING_CERT_PASSWORD` secrets, and publishes it as a GitHub release, where Plugin Manager finds it (it is listed in its own catalog).

## Development

```bash
# service (port 34051), auth bypass for local UI work
cd src/Service
ASPNETCORE_ENVIRONMENT=Development PLUGIN_MANAGER_ROOT=/tmp/pm \
PluginManager__DisableAuthorizationInDevelopment=true dotnet run

# tests
dotnet test tests/Service.Tests

# UI
cd src/UI && npm install && npm run start
```

Without a VSPC server, plugin registration retries in the background; the catalog endpoints work, but the UI's VSPC calls (installed plugins, install, remove) need a VSPC portal. On a machine with only the .NET 10 runtime, set `DOTNET_ROLL_FORWARD=Major` to run the .NET 8 service.
