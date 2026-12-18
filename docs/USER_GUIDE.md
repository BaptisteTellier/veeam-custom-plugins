# Plugin Manager user guide

This guide covers how to install the Plugin Manager, its capabilities, and its limitations.

## Installing the plugin

1. Download `PluginManager.<version>.nupkg` from this repository's [releases](https://github.com/VeeamHub/veeam-custom-plugins/releases).
2. Upload it in **VSPC > Configuration > Plugin Library > Catalog > Upload Custom Plugin**.
3. Open it from **Configuration > Plugin Library > Catalog > Plugin Manager**. The plugin has two pages: **Plugins** and **Settings**.

Only users with the **Portal Administrator** role can open and use the plugin.

The VSPC server needs outbound HTTPS access to `api.github.com`, `github.com`, `raw.githubusercontent.com` and `*.githubusercontent.com` (where GitHub serves release files). The browser only talks to VSPC.

## Capabilities

### Plugins

- Lists every plugin in the catalog with its author, description, the version VSPC has installed and the newest release on GitHub. Filter by name or by status: installed, updates available or not installed.
- **Install** a plugin's newest release, **Update** an installed plugin to it, or **Remove** an installed plugin. Installing asks whether to make the plugin available to all organizations or only to the provider until access is granted; an update keeps the plugin's current setting. The hidden **Available to all organizations** column shows that setting for each installed plugin.
- **Details** shows a plugin's repository, package and plugin IDs, minimum VSPC version and release notes, and installs any of its last 20 releases, including an older one.
- Every package is checked before it reaches VSPC: its SHA-256 checksum, its package ID and version, its plugin ID, its service port and that it's signed with a certificate the catalog lists for that plugin. VSPC then verifies the signature as it does for any upload.
- A plugin isn't installed if another program on the VSPC server already uses its service port, such as another plugin: VSPC can't run two plugins on one port, and one of them would show as **Disconnected**. The message names the program holding the port.
- Plugin Manager can update itself; the page reloads when the new version is running. It can't remove itself.
- Each install, update and removal is written to the plugin log with the administrator who started it.
- Every 12 hours Plugin Manager compares the installed plugins with the catalog. When a new version is released, Portal Administrators get a notification in the VSPC web UI (the bell icon) listing the plugins with updates. Each version is announced once.

### Settings

- Read the catalog from another https URL or from a file on one of the VSPC server's own drives, for example a fork with your own plugins or an offline copy. Network shares and plain-http addresses aren't accepted.
- Show releases marked as pre-releases.
- Save a GitHub token (stored encrypted) to raise GitHub's API rate limit from 60 to 5,000 requests an hour, and to read a catalog and plugins in private repositories. The token is sent only to `raw.githubusercontent.com` (for the catalog) and the GitHub API (for releases and packages); GitHub's redirect to its file storage doesn't get it.
  - Use a fine-grained token with read-only access: repository access **Public repositories** (read-only) is enough for public plugins; for private repositories, grant read-only **Contents** access to those repositories only. Give it an expiry date.
  - The token is encrypted on the VSPC server, and only SYSTEM, local administrators and the account the plugin runs as can read the files needed to decrypt it. A local administrator can always get the token, so a read-only token keeps the damage small if one does.

## Notes and limitations

- The VSPC REST API can list and uninstall plugins but has no install endpoint. Plugin Manager installs plugins by using the same private API endpoint that the VSPC web UI uses - **Upload Custom Plugin**. That endpoint is internal to VSPC and may change between VSPC versions.
- Catalog and release information is cached for 15 minutes. **Refresh** reads it again.
- If the catalog can't be read, a warning is shown and only Plugin Manager itself is listed, from the copy built into the installed version.
- Removing a plugin doesn't delete the data it keeps locally; VSPC reuses that data if the plugin is installed again.
