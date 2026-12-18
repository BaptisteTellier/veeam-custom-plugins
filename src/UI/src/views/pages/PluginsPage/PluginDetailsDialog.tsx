/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    ACTION_VIEW,
    ComboboxKit,
    DIALOG_SIZE,
    LinkButton,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StatusIcon,
    Text,
    TEXT_VIEW,
    TEXT_WEIGHT,
    useGlobalLang,
    VspcDialog,
} from '@veeam-vspc/shared/components';
import { ICON_SIZES } from '@veeam-vspc/shared/icons';

import type { PluginManagerLang } from 'configs/languages';

import { compareVersions, format, formatDate, formatSize } from 'core';
import { describeStatus } from './plugin-status';
import { ReleaseNotes } from './ReleaseNotes';
import { fieldLabelStyle, notesStyle } from './styles';

import type { PluginRelease, PluginRow } from 'core';

export interface PluginDetailsDialogProps {
    row: PluginRow;
    busy: boolean;
    onInstall: (row: PluginRow, release: PluginRelease) => void;
    deactivate: () => void;
}

const openExternal = (url: string) => window.open(url, '_blank', 'noopener,noreferrer');

export const PluginDetailsDialog: React.FC<PluginDetailsDialogProps> = ({ row, busy, onInstall, deactivate }) => {
    const lang = useGlobalLang<PluginManagerLang>();
    const [version, setVersion] = useState<string | undefined>(row.latestVersion ?? undefined);
    const release = row.releases.find(r => r.version === version);
    const { status, text } = describeStatus(row, lang);

    const field = (label: string, value: React.ReactNode) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.start}>
            <div style={fieldLabelStyle}><Text weight={TEXT_WEIGHT.semiBold}>{`${label}:`}</Text></div>
            <div style={{ minWidth: 0, wordBreak: 'break-word' }}>{value}</div>
        </StackView>
    );

    const installedVersion = row.installed?.version;
    const isInstalledVersion = !!release && !!installedVersion && compareVersions(release.version, installedVersion) === 0;
    const actionText = !installedVersion ? lang.INSTALL : isInstalledVersion ? lang.INSTALL_VERSION : lang.UPDATE;

    return (
        <VspcDialog
            header={row.name}
            title={row.description}
            onRequestClose={deactivate}
            actions={[
                {
                    text: actionText,
                    view: ACTION_VIEW.primary,
                    // Reinstalling the installed version changes nothing, so it isn't offered.
                    disabled: busy || !release || isInstalledVersion,
                    onClick: () => {
                        deactivate();
                        onInstall(row, release!);
                    },
                },
                { text: lang.CLOSE, onClick: deactivate, view: ACTION_VIEW.secondary },
            ]}
            size={{ width: '800px', height: DIALOG_SIZE.auto }}
            limitDimensions
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.l} style={{ width: '100%' }}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                    {field(lang.STATUS, (
                        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                            <StatusIcon status={status} size={ICON_SIZES.m} />
                            <Text>{installedVersion ? `${text} · ${installedVersion}` : text}</Text>
                        </StackView>
                    ))}
                    {field(lang.AUTHOR, <Text>{row.author}</Text>)}
                    {field(lang.REPOSITORY, <LinkButton onClick={() => openExternal(row.repositoryUrl)}>{row.repository}</LinkButton>)}
                    {row.homepage && field(lang.HOMEPAGE, <LinkButton onClick={() => openExternal(row.homepage!)}>{row.homepage}</LinkButton>)}
                    {row.minVspcVersion && field(lang.MIN_VSPC_VERSION, <Text>{`${row.minVspcVersion}+`}</Text>)}
                    {row.tags.length > 0 && field(lang.TAGS, <Text>{row.tags.join(', ')}</Text>)}
                    {field(lang.PACKAGE_ID, <Text>{row.packageId}</Text>)}
                    {field(lang.PLUGIN_ID, <Text>{row.pluginId}</Text>)}
                    {field(lang.SERVICE_PORT, <Text>{String(row.serviceHttpPort)}</Text>)}
                </StackView>

                {row.releasesError && <Text view={TEXT_VIEW.error}>{row.releasesError}</Text>}

                {row.releases.length > 0 && (
                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s} style={{ width: '100%' }}>
                        {field(lang.VERSION, (
                            <ComboboxKit
                                data={row.releases}
                                value={version}
                                valueGetter={r => r.version}
                                textGetter={r => [
                                    r.version,
                                    r.prerelease ? lang.PRERELEASE : null,
                                    r.version === installedVersion ? lang.STATUS_INSTALLED : null,
                                    formatDate(r.publishedUtc),
                                ].filter(Boolean).join(' · ')}
                                onChange={value => setVersion(value ?? undefined)}
                                size='360px'
                            />
                        ))}
                        {release && (
                            <>
                                {field(lang.PACKAGE_FILE, <Text>{`${release.assetName} (${formatSize(release.assetSize)})`}</Text>)}
                                <Text view={TEXT_VIEW.secondary}>{release.sha256 ? lang.SHA256_PUBLISHED : lang.SHA256_NOT_PUBLISHED}</Text>
                                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                                    <Text weight={TEXT_WEIGHT.semiBold}>{release.name || format('{0} {1}', lang.RELEASE_NOTES, release.tag)}</Text>
                                    {release.htmlUrl && <LinkButton onClick={() => openExternal(release.htmlUrl!)}>{lang.VIEW_ON_GITHUB}</LinkButton>}
                                </StackView>
                                {release.notes?.trim()
                                    ? <ReleaseNotes markdown={release.notes} />
                                    : <div style={notesStyle}><Text view={TEXT_VIEW.secondary}>{lang.NO_RELEASE_NOTES}</Text></div>}
                            </>
                        )}
                    </StackView>
                )}
            </StackView>
        </VspcDialog>
    );
};
