/**
 * Copyright © Veeam Software Group GmbH.
 */

export const formatDateTime = (iso?: string | null): string =>
    (iso ? new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '');

export const formatDate = (iso?: string | null): string =>
    (iso ? new Date(iso).toLocaleDateString(undefined, { dateStyle: 'medium' }) : '');

export const formatSize = (bytes: number): string => {
    if (bytes < 1024) {
        return `${bytes} B`;
    }
    if (bytes < 1024 * 1024) {
        return `${(bytes / 1024).toFixed(1)} KB`;
    }
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
};

/** Replaces {0}, {1}, … with the arguments. */
export const format = (template: string, ...args: Array<string | number | null | undefined>): string =>
    template.replace(/\{(\d+)\}/g, (match, index) => String(args[Number(index)] ?? ''));

export const getErrorMessage = (error: unknown): string => {
    const anyError = error as { errors?: { message?: string; }[]; message?: string; } | Array<{ message?: string; }>;
    if (Array.isArray(anyError)) {
        return anyError.find(e => e && typeof e === 'object' && e.message)?.message ?? 'Request failed.';
    }
    return anyError?.errors?.[0]?.message ?? anyError?.message ?? 'Request failed.';
};

/** Normalizes a plugin ID (dashed UUID or 32 hex digits) to lowercase hex without dashes. */
export const normalizePluginId = (id?: string | null): string => (id ?? '').replace(/[{}-]/g, '').toLowerCase();

/** 32 hex digits → dashed UUID, as the VSPC REST API expects in paths. */
export const toDashedPluginId = (id: string): string => {
    const hex = normalizePluginId(id);
    return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
};
