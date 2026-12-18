/**
 * Copyright © Veeam Software Group GmbH.
 */

import { useMemo } from 'react';
import { useGlobalServices } from '@veeam-vspc/shared/components';

import type { RequestSuccessResponse } from '@veeam-vspc/shared/vspc/interfaces';

import { getPluginManagerApiUrl } from './url-helpers';

import type {
    AboutInfo,
    AuditEntry,
    CatalogView,
    PackageContent,
    PluginManagerSettings,
    PluginManagerSettingsInput,
} from '../interfaces';

// Plugin endpoints are absolute (/plugins/{id}/api/v1/...), so the VSPC REST prefix must be skipped.
const options = { skipRestPrefix: true };

// For calls whose errors the plugin shows itself, so VSPC doesn't show a second popup.
const handledOptions = { skipRestPrefix: true, notShowDefaultError: true };

const unwrap = <T>(promise: Promise<unknown>): Promise<T> =>
    promise.then(response => (response as RequestSuccessResponse<T>).data);

/** Calls to this plugin's own service. */
export const usePluginManagerApi = () => {
    const { transportService } = useGlobalServices();

    return useMemo(() => ({
        getAbout: () => unwrap<AboutInfo>(transportService.get(getPluginManagerApiUrl('/about'), undefined, options)),
        getCatalog: () => unwrap<CatalogView>(transportService.get(getPluginManagerApiUrl('/catalog'), undefined, handledOptions)),
        refreshCatalog: () => unwrap<CatalogView>(transportService.post(getPluginManagerApiUrl('/catalog/refresh'), {}, handledOptions)),
        downloadPackage: (pluginId: string, version: string) => unwrap<PackageContent>(transportService.get(
            getPluginManagerApiUrl(`/catalog/${encodeURIComponent(pluginId)}/releases/${encodeURIComponent(version)}/package`),
            undefined,
            handledOptions,
        )),
        getSettings: () => unwrap<PluginManagerSettings>(transportService.get(getPluginManagerApiUrl('/settings'), undefined, options)),
        saveSettings: (input: PluginManagerSettingsInput) =>
            unwrap<PluginManagerSettings>(transportService.put<PluginManagerSettingsInput, unknown>(getPluginManagerApiUrl('/settings'), input, handledOptions)),
        // Best effort: an audit entry that can't be written must not turn a finished install into an error.
        audit: (entry: AuditEntry) =>
            transportService.post<AuditEntry, unknown>(getPluginManagerApiUrl('/audit'), entry, handledOptions).catch(() => undefined),
    }), [transportService]);
};

export type PluginManagerApi = ReturnType<typeof usePluginManagerApi>;
