/**
 * Copyright © Veeam Software Group GmbH.
 */

/** A GitHub release of a catalog plugin (from the plugin service). */
export interface PluginRelease {
    version: string;
    tag: string;
    name?: string | null;
    publishedUtc?: string | null;
    prerelease: boolean;
    htmlUrl?: string | null;
    notes?: string | null;
    assetName: string;
    assetSize: number;
    downloadUrl: string;
    sha256?: string | null;
}

/** A plugin listed in the catalog, with its releases newest first. */
export interface CatalogPlugin {
    /** 32 lowercase hex digits, no dashes. */
    pluginId: string;
    packageId: string;
    name: string;
    description: string;
    author: string;
    repository: string;
    repositoryUrl: string;
    homepage?: string | null;
    minVspcVersion?: string | null;
    /** The plugin's serviceHttpPort; two plugins on one port can't both run in VSPC. */
    serviceHttpPort: number;
    tags: string[];
    latestVersion?: string | null;
    releases: PluginRelease[];
    releasesError?: string | null;
}

export interface CatalogView {
    source: string;
    fromFallback: boolean;
    fetchedUtc: string;
    warnings: string[];
    plugins: CatalogPlugin[];
}

export interface AboutInfo {
    pluginId: string;
    packageId: string;
    name: string;
    version: string;
}

export interface PluginManagerSettings {
    catalogUrl: string;
    catalogUrlOverride?: string | null;
    defaultCatalogUrl: string;
    includePrereleases: boolean;
    gitHubTokenSet: boolean;
}

export interface PluginManagerSettingsInput {
    catalogUrl?: string | null;
    includePrereleases: boolean;
    gitHubToken?: string | null;
    clearGitHubToken: boolean;
}

export interface PackageContent {
    fileName: string;
    packageId: string;
    version: string;
    pluginId: string;
    sha256: string;
    size: number;
    /** Base64. */
    content: string;
}

export type AuditAction = 'Install' | 'Update' | 'Remove';

export interface AuditEntry {
    action: AuditAction;
    pluginId?: string;
    name?: string;
    version?: string;
    fromVersion?: string;
    succeeded: boolean;
    message?: string;
}

/** An installed plugin, as the VSPC REST API (GET /api/v3/plugins/) reports it. */
export interface InstalledPlugin {
    /** Dashed UUID. */
    pluginId: string;
    name: string;
    version: string;
    availableVersions?: string[];
    enabled: boolean;
    /** Who may use the plugin, as set in Configuration > Catalog > Plugin Settings. */
    organizationPermissionRules?: {
        /** Whether organizations without a rule of their own may use the plugin. */
        organizationsAreAllowedByDefault: boolean;
    } | null;
}

export type PluginStatus = 'NotInstalled' | 'Installed' | 'UpdateAvailable' | 'Disabled' | 'NewerThanCatalog' | 'NoReleases';

/** A catalog plugin joined with what VSPC has installed. */
export interface PluginRow extends CatalogPlugin {
    installed?: InstalledPlugin;
    status: PluginStatus;
    isSelf: boolean;
}
