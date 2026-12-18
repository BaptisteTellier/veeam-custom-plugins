# Publishing a plugin to the catalog

Plugin Manager offers the plugins listed in [catalog/plugins.json](../catalog/plugins.json). ***A plugin is listed once; new versions reach every Plugin Manager as soon as they are released on GitHub, without another change to the catalog.***

## 1. Release the plugin on GitHub

The plugin must be built from [Veeam's VSPC plugin template](https://www.veeam.com/download_add_packs/availability-console/kb4311/) (a signed `.nupkg` with `content/any/any/plugin.manifest.xml`), in a public GitHub repository.

For each version:

1. Raise `<version>` in the `.nuspec`.
2. Build and sign the package. Its package ID must not start with `Veeam`.
3. Create a GitHub release and attach the `.nupkg` as an asset. Keep the file name `dotnet pack` gives it, `<packageId>.<version>.nupkg`; Plugin Manager reads the version from it (or from the tag, `v1.2.3`, if the name differs).

Plugin Manager checks that the package's `<id>` and `<version>` match the catalog and the release, that the manifest's `<pluginId>` matches the catalog, and that the package is signed with a certificate the catalog lists for your plugin (`signingCertificates`, below). GitHub publishes a SHA-256 digest for each asset, which Plugin Manager checks as well.

Sign every release with the same certificate. A package signed with a certificate the catalog doesn't list is refused, so before you change certificates, add the new one to `signingCertificates` and keep the old one listed until no release you still offer is signed with it.

Use a certificate of your own, protected by a strong password, and keep its key file private. The catalog check refuses:

- packages signed with the test certificate that `create_sign_certificate.ps1` makes (subject `CN=NuGet Test Developer, OU=Use for testing purposes ONLY`). Change the subject in your copy of the script before you run it. The scripts ask for the password (or take it from `--password` or `CERT_PASSWORD`) instead of storing one; choose a strong one and don't commit it.
- a `.p12` or `.pfx` file in your repository's default branch, a release or the package that opens with the script's default password, an empty password, `password`, or a password that your repository's `create_sign_certificate.ps1`, `create_sign_certificate.sh` or `build` scripts set. A script that sets a password of its own is reported as a warning, because anyone can read it: have the scripts read the password from `CERT_PASSWORD` instead. Anyone could sign packages with that key. Other key files found there are reported as warnings: keep key files out of the repository and releases (store the certificate in a secret, as the release workflow does).

The check can't see the password of a key file you keep to yourself, so it can't tell whether you changed it.

Releases marked **pre-release** are only offered when an administrator turns on **Show pre-releases**. Draft releases are never offered.

## 2. Add the plugin to the catalog

Open a pull request that adds an entry to `catalog/plugins.json`, keeping the list sorted by name:

```json
{
  "pluginId": "0123456789abcdef0123456789abcdef",
  "packageId": "MyPlugin",
  "name": "My Plugin",
  "description": "One sentence on what the plugin does, up to 300 characters.",
  "author": "Your Name",
  "repository": "your-account/your-plugin",
  "serviceHttpPort": 33301,
  "signingCertificates": ["0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF"],
  "homepage": "https://example.com/my-plugin",
  "minVspcVersion": "9.4",
  "tags": ["reporting"]
}
```

| Property | Required | Description |
|----------|----------|-------------|
| `pluginId` | yes | `<pluginId>` from the plugin's `plugin.manifest.xml`: 32 lowercase hex digits, no dashes. |
| `packageId` | yes | `<id>` from the plugin's `.nuspec`. |
| `name` | yes | Display name, up to 80 characters. |
| `description` | yes | Up to 300 characters. |
| `author` | yes | Person or organization maintaining the plugin. |
| `repository` | yes | GitHub repository as `owner/name`. |
| `serviceHttpPort` | yes | `<serviceHttpPort>` from the plugin's `plugin.manifest.xml`. It must differ from every other plugin's port in the catalog: VSPC can't run two plugins on one port, and the one that can't start shows as **Disconnected**. If your port is taken, change it in your manifest and publish a new release. |
| `signingCertificates` | yes | SHA-256 fingerprints of the certificates your packages are signed with: 1 to 5, 64 hex digits each (colons are allowed). To read it from a signed package, run `dotnet nuget verify --all <package>.nupkg -v n` and copy the **SHA256 hash** under the first **Subject Name** (the signer, not the timestamp authority). Anyone who can publish a release in your repository but doesn't have this certificate can't get a package installed. |
| `assetPattern` | no | Wildcard for the asset to install, when a release attaches more than one `.nupkg`, for example `MyPlugin.*.nupkg`. |
| `homepage` | no | Documentation URL (https). |
| `minVspcVersion` | no | Oldest supported VSPC version. Administrators on older versions are warned before installing. |
| `tags` | no | Up to 10 lowercase words. |

In the same pull request, add a row for the plugin to the [plugins table](../README.md) in `README.md`, keeping it sorted by name. Link the name to the plugin's repository and use the catalog `description`:

```markdown
| [My Plugin](https://github.com/your-account/your-plugin) | One sentence on what the plugin does, up to 300 characters. |
```

The [Catalog workflow](../.github/workflows/catalog.yml) checks the pull request: it downloads the newest package of every listed plugin and runs the checks above, including the signing certificate (this needs `openssl`). To run them yourself:

```bash
GITHUB_TOKEN=<token> python3 tools/validate_catalog.py --check-packages
```

The workflow also runs weekly, so a repository that is deleted or stops publishing packages is noticed.

## Removing a plugin from the catalog

Delete its entry from `catalog/plugins.json` and its row from the [plugins table](../README.md) in `README.md`. Installed copies keep working; Plugin Manager just stops offering it.
