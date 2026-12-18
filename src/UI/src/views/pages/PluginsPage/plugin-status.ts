/**
 * Copyright © Veeam Software Group GmbH.
 */

import { STATUSES } from '@veeam-vspc/shared/components';

import type { PluginManagerLang } from 'configs/languages';
import { hasUpdate } from 'core';

import type { PluginRow, PluginStatus } from 'core';

export const describeStatus = (row: PluginRow, lang: PluginManagerLang): { status: STATUSES; text: string; } => {
    const map: Record<PluginStatus, { status: STATUSES; text: string; }> = {
        NotInstalled: { status: STATUSES.neutral, text: lang.STATUS_NOT_INSTALLED },
        Installed: { status: STATUSES.success, text: lang.STATUS_INSTALLED },
        UpdateAvailable: { status: STATUSES.warning, text: lang.STATUS_UPDATE_AVAILABLE },
        Disabled: { status: STATUSES.neutral, text: lang.STATUS_DISABLED },
        NewerThanCatalog: { status: STATUSES.info, text: lang.STATUS_NEWER_THAN_CATALOG },
        NoReleases: { status: STATUSES.error, text: lang.STATUS_NO_RELEASES },
    };
    return map[row.status];
};

export type StatusFilter = 'all' | 'installed' | 'updates' | 'notInstalled';

export const matchesFilter = (row: PluginRow, search?: string, status?: StatusFilter): boolean => {
    const term = search?.trim().toLowerCase();
    if (term && ![row.name, row.description, row.author, row.repository, ...row.tags].some(value => value?.toLowerCase().includes(term))) {
        return false;
    }
    switch (status) {
        case 'installed':
            return !!row.installed;
        case 'updates':
            return hasUpdate(row);
        case 'notInstalled':
            return !row.installed;
        default:
            return true;
    }
};
