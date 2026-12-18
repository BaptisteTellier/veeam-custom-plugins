/**
 * Copyright © Veeam Software Group GmbH.
 */

import { useMemo } from 'react';
import { useGlobalServices } from '@veeam-vspc/shared/components';

import type { RequestSuccessResponse } from '@veeam-vspc/shared/vspc/interfaces';

import { toDashedPluginId } from './formatters';

import type { InstalledPlugin } from '../interfaces';

/**
 * Calls VSPC itself, as the signed-in Portal Administrator, the same way VSPC's own Configuration > Catalog > Plugin Settings page does:
 *
 * - The public REST API (/api/v3) lists installed plugins (GET /plugins/), reads VSPC's version (GET /about) and
 *   uninstalls plugins (DELETE /plugins/{pluginId}).
 * - The portal's internal UI API (/uiapi) takes a package upload (POST /plugins/, streamed like VSPC's
 *   "Upload Custom Plugin" button) and switches an installed plugin to another version VSPC already holds
 *   (POST /plugins/{pluginId}/ with packageId and version). These are the calls PluginsApiService in
 *   @veeam-vspc/shared/vspc/api-services/web-ui/plugins.service.ts makes; the REST API has no install endpoint.
 */
export const VSPC_UPLOAD_URL = '/plugins/';

/** Uploads larger than this are sent in chunks, keeping each request under web server request size limits. */
const UPLOAD_CHUNK_BYTES = 5 * 1024 * 1024;

const handledOptions = { notShowDefaultError: true };

export interface UploadProgress {
    /** 0–100. */
    done: number;
}

export const useVspcPluginsApi = () => {
    const { transportService, fileTransportService } = useGlobalServices();

    return useMemo(() => ({
        getInstalledPlugins: () => transportService.get('/plugins/', undefined, handledOptions)
            .then(response => ((response as RequestSuccessResponse<InstalledPlugin[]>).data ?? [])),

        getVspcVersion: () => transportService.get('/about', undefined, handledOptions)
            .then(response => (response as RequestSuccessResponse<{ serverVersion?: string; }>).data?.serverVersion ?? null)
            .catch(() => null),

        uploadPackage: (file: File, allowToOrganizationsByDefault: boolean, onProgress?: (progress: UploadProgress) => void) =>
            fileTransportService.uploadFilesByStream(VSPC_UPLOAD_URL, [{ blobFile: file }], {
                ...handledOptions,
                extraQueryParams: { allowToOrganizationsByDefault },
                streamOptions: {
                    chunkSize: UPLOAD_CHUNK_BYTES,
                    progress: data => onProgress?.({ done: Math.min(100, Math.max(0, data.done)) }),
                },
            }),

        installVersion: (pluginId: string, packageId: string, version: string, allowToOrganizationsByDefault: boolean) => {
            const form = new FormData();
            form.append('packageId', packageId);
            form.append('version', version);
            form.append('allowToOrganizationsByDefault', String(allowToOrganizationsByDefault));
            return fileTransportService.uploadFormData(`/plugins/${toDashedPluginId(pluginId)}/`, form, handledOptions);
        },

        uninstall: (pluginId: string) => transportService.delete(`/plugins/${toDashedPluginId(pluginId)}`, undefined, handledOptions),
    }), [transportService, fileTransportService]);
};

export type VspcPluginsApi = ReturnType<typeof useVspcPluginsApi>;
