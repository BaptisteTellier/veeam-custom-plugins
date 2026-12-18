/**
 * Copyright © Veeam Software Group GmbH.
 */

interface ParsedVersion {
    numbers: number[];
    prerelease: string[];
}

/** Parses NuGet-style versions (1.2.3, 1.2.3.4, v1.2.3-beta.1+build); null if the text isn't one. Mirrors PluginVersion.cs. */
const parseVersion = (text?: string | null): ParsedVersion | null => {
    if (!text) {
        return null;
    }
    let value = text.trim().replace(/^[vV]/, '');
    value = value.split('+')[0];
    const dash = value.indexOf('-');
    const core = dash >= 0 ? value.slice(0, dash) : value;
    const pre = dash >= 0 ? value.slice(dash + 1) : '';
    const parts = core.split('.');
    if (parts.length < 1 || parts.length > 4 || parts.some(p => !/^\d+$/.test(p)) || (dash >= 0 && !pre)) {
        return null;
    }
    const numbers = [0, 0, 0, 0];
    parts.forEach((p, i) => { numbers[i] = Number(p); });
    return { numbers, prerelease: pre ? pre.split('.') : [] };
};

const compareLabel = (a: string, b: string): number => {
    const aNum = /^\d+$/.test(a);
    const bNum = /^\d+$/.test(b);
    if (aNum && bNum) {
        return Math.sign(Number(a) - Number(b));
    }
    if (aNum !== bNum) {
        return aNum ? -1 : 1;
    }
    const x = a.toLowerCase();
    const y = b.toLowerCase();
    return x < y ? -1 : x > y ? 1 : 0;
};

/** Negative if left is older, positive if newer, 0 if equal. Text that isn't a version sorts first. */
export const compareVersions = (left?: string | null, right?: string | null): number => {
    const l = parseVersion(left);
    const r = parseVersion(right);
    if (!l || !r) {
        if (l || r) {
            return l ? 1 : -1;
        }
        return (left ?? '') < (right ?? '') ? -1 : (left ?? '') > (right ?? '') ? 1 : 0;
    }
    for (let i = 0; i < 4; i++) {
        if (l.numbers[i] !== r.numbers[i]) {
            return Math.sign(l.numbers[i] - r.numbers[i]);
        }
    }
    // A prerelease sorts before its release.
    if (!l.prerelease.length || !r.prerelease.length) {
        if (!l.prerelease.length && !r.prerelease.length) {
            return 0;
        }
        return l.prerelease.length ? -1 : 1;
    }
    for (let i = 0; i < Math.min(l.prerelease.length, r.prerelease.length); i++) {
        const c = compareLabel(l.prerelease[i], r.prerelease[i]);
        if (c !== 0) {
            return c;
        }
    }
    return Math.sign(l.prerelease.length - r.prerelease.length);
};

export const sameVersion = (left?: string | null, right?: string | null): boolean => compareVersions(left, right) === 0;
