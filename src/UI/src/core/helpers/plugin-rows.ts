/**
 * Copyright © Veeam Software Group GmbH.
 */

import { compareVersions } from './versions';
import { normalizePluginId } from './formatters';

import type { CatalogPlugin, InstalledPlugin, PluginRow, PluginStatus } from '../interfaces';

const statusOf = (plugin: CatalogPlugin, installed?: InstalledPlugin): PluginStatus => {
    if (!installed) {
        return plugin.latestVersion ? 'NotInstalled' : 'NoReleases';
    }
    if (installed.enabled === false) {
        return 'Disabled';
    }
    if (!plugin.latestVersion) {
        return 'Installed';
    }
    const c = compareVersions(installed.version, plugin.latestVersion);
    return c < 0 ? 'UpdateAvailable' : c > 0 ? 'NewerThanCatalog' : 'Installed';
};

/** Joins catalog plugins with the plugins VSPC has installed, by plugin ID. */
export const buildPluginRows = (plugins: CatalogPlugin[], installed: InstalledPlugin[], selfPluginId?: string): PluginRow[] => {
    const byId = new Map(installed.map(p => [normalizePluginId(p.pluginId), p]));
    return plugins.map((plugin) => {
        const match = byId.get(plugin.pluginId);
        return {
            ...plugin,
            installed: match,
            status: statusOf(plugin, match),
            isSelf: !!selfPluginId && normalizePluginId(selfPluginId) === plugin.pluginId,
        };
    });
};

/** True when a newer catalog release than the installed version exists (also for disabled plugins). */
export const hasUpdate = (row: PluginRow): boolean =>
    !!row.installed && !!row.latestVersion && compareVersions(row.installed.version, row.latestVersion) < 0;
