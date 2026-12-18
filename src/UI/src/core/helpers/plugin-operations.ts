/**
 * Copyright © Veeam Software Group GmbH.
 */

import { format, normalizePluginId } from './formatters';
import { sameVersion } from './versions';

import type { PluginManagerApi } from './plugin-manager-api';
import type { VspcPluginsApi } from './vspc-plugins-api';
import type { CatalogPlugin, InstalledPlugin, PluginRelease } from '../interfaces';
import type { PluginManagerLang } from 'configs/languages';

const POLL_INTERVAL_MS = 3_000;
const INSTALL_TIMEOUT_MS = 10 * 60_000;
const REMOVE_TIMEOUT_MS = 5 * 60_000;
// If VSPC hasn't switched to the uploaded version by then, ask it to (an upload of a newer version may only add it).
const ACTIVATE_AFTER_MS = 20_000;

export type OperationOutcome = 'done' | 'timeout';

/** A stage of an install, update or removal. */
export type OperationPhase = 'download' | 'upload' | 'install' | 'activate' | 'remove';

/** Progress of an operation: the stage, a short status for the Status column and the full text for the progress box. */
export interface OperationStep {
    phase: OperationPhase;
    status: string;
    detail: string;
}

interface OperationContext {
    api: PluginManagerApi;
    vspc: VspcPluginsApi;
    lang: PluginManagerLang;
    onStep: (step: OperationStep) => void;
}

const delay = (ms: number) => new Promise(resolve => setTimeout(resolve, ms));

const base64ToBytes = (base64: string): Uint8Array<ArrayBuffer> => {
    const binary = atob(base64);
    const bytes = new Uint8Array(new ArrayBuffer(binary.length));
    for (let i = 0; i < binary.length; i++) {
        bytes[i] = binary.charCodeAt(i);
    }
    return bytes;
};

const findInstalled = async (vspc: VspcPluginsApi, pluginId: string): Promise<InstalledPlugin | undefined> => {
    const installed = await vspc.getInstalledPlugins();
    return installed.find(p => normalizePluginId(p.pluginId) === pluginId);
};

/**
 * Installs or updates a catalog plugin to the given release: the plugin service downloads and checks the package, the
 * browser uploads it to VSPC, then VSPC is polled until it reports that version installed.
 */
export const installRelease = async (
    { api, vspc, lang, onStep }: OperationContext,
    plugin: CatalogPlugin,
    release: PluginRelease,
    allowToOrganizationsByDefault: boolean,
): Promise<OperationOutcome> => {
    onStep({ phase: 'download', status: lang.OP_DOWNLOADING, detail: format(lang.STEP_DOWNLOADING, release.assetName) });
    const pkg = await api.downloadPackage(plugin.pluginId, release.version);
    const file = new File([base64ToBytes(pkg.content)], pkg.fileName, { type: 'application/octet-stream' });

    const uploading = (done: number) => onStep({
        phase: 'upload',
        status: format(lang.OP_UPLOADING, done),
        detail: format(lang.STEP_UPLOADING, pkg.fileName, done),
    });
    uploading(0);
    await vspc.uploadPackage(file, allowToOrganizationsByDefault, progress => uploading(progress.done));

    onStep({ phase: 'install', status: lang.OP_INSTALLING, detail: format(lang.STEP_INSTALLING, plugin.name, release.version) });
    const started = Date.now();
    let activationRequested = false;
    while (Date.now() - started < INSTALL_TIMEOUT_MS) {
        await delay(POLL_INTERVAL_MS);
        let current: InstalledPlugin | undefined;
        try {
            current = await findInstalled(vspc, plugin.pluginId);
        } catch {
            // VSPC can be briefly busy while it deploys a plugin; keep waiting.
            continue;
        }

        if (current && sameVersion(current.version, release.version)) {
            return 'done';
        }

        if (!activationRequested && Date.now() - started > ACTIVATE_AFTER_MS
            && (!current || (current.availableVersions ?? []).some(v => sameVersion(v, release.version)))) {
            activationRequested = true;
            onStep({ phase: 'activate', status: lang.OP_ACTIVATING, detail: format(lang.STEP_ACTIVATING, plugin.name, release.version) });
            try {
                await vspc.installVersion(plugin.pluginId, plugin.packageId, release.version, allowToOrganizationsByDefault);
            } catch {
                // VSPC may still be installing the upload on its own; polling decides the outcome.
            }
            onStep({ phase: 'install', status: lang.OP_INSTALLING, detail: format(lang.STEP_INSTALLING, plugin.name, release.version) });
        }
    }
    return 'timeout';
};

/** Uninstalls a plugin through the VSPC REST API and waits until VSPC no longer lists it. */
export const removePlugin = async ({ vspc, lang, onStep }: OperationContext, plugin: CatalogPlugin): Promise<OperationOutcome> => {
    onStep({ phase: 'remove', status: lang.OP_REMOVING, detail: format(lang.STEP_REMOVING, plugin.name) });
    await vspc.uninstall(plugin.pluginId);

    const started = Date.now();
    while (Date.now() - started < REMOVE_TIMEOUT_MS) {
        try {
            if (!await findInstalled(vspc, plugin.pluginId)) {
                return 'done';
            }
        } catch {
            // Keep waiting; see installRelease.
        }
        await delay(POLL_INTERVAL_MS);
    }
    return 'timeout';
};
