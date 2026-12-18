/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Spinner } from '@veeam/components';
import { ICON_SIZES } from '@veeam-vspc/shared/icons';
import {
    ACTION_VIEW,
    DIALOG_SIZE,
    LinkButton,
    PortalSpinner,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    STATUSES,
    StatusIcon,
    Text,
    TEXT_VIEW,
    useGlobalLang,
    useGlobalServices,
    useModal,
    VspcDialog,
} from '@veeam-vspc/shared/components';

import type { PluginManagerLang } from 'configs/languages';

import {
    buildPluginRows,
    compareVersions,
    format,
    formatDateTime,
    getErrorMessage,
    hasUpdate,
    installRelease,
    removePlugin,
    usePluginManagerApi,
    useVspcPluginsApi,
} from 'core';
import { InstallConfirmDialog } from './InstallConfirmDialog';
import { PluginDetailsDialog } from './PluginDetailsDialog';
import { PluginList } from './PluginList';
import { pageStyle } from './styles';

import type { StatusFilter } from './plugin-status';
import { OperationStatusContext } from './operation-status';

import type { FinishedOperation, OperationStatusValue, RunningOperation } from './operation-status';

import type { AboutInfo, AuditAction, CatalogView, InstalledPlugin, OperationStep, PluginRelease, PluginRow } from 'core';

/** The next state of a running operation: a step of the same stage replaces the current one (upload percentages), a new stage is added to the log. */
const advance = (current: RunningOperation, step: OperationStep): RunningOperation => {
    const last = current.log[current.log.length - 1];
    const log = last?.phase === step.phase
        ? [...current.log.slice(0, -1), { ...last, detail: step.detail }]
        : [...current.log, { phase: step.phase, detail: step.detail, startedAt: new Date() }];
    return { ...current, status: step.status, detail: step.detail, log };
};

const isYes = (button: unknown) => String(button) === 'Yes';

export const PluginsPage: React.FC = () => {
    const lang = useGlobalLang<PluginManagerLang>();
    const { notificationService } = useGlobalServices();
    const api = usePluginManagerApi();
    const vspc = useVspcPluginsApi();

    const [about, setAbout] = useState<AboutInfo | null>(null);
    const [vspcVersion, setVspcVersion] = useState<string | null>(null);
    const [catalog, setCatalog] = useState<CatalogView | null>(null);
    const [vspcError, setVspcError] = useState<string | null>(null);
    const [operation, setOperation] = useState<RunningOperation | null>(null);
    const [problems, setProblems] = useState<Record<string, FinishedOperation>>({});
    // The plugin whose progress box is open.
    const [progressPluginId, setProgressPluginId] = useState<string | null>(null);
    const [error, setError] = useState<string | null>(null);
    // Changing the key remounts the grid so it reloads after an operation.
    const [listKey, setListKey] = useState(0);
    const [updateCount, setUpdateCount] = useState(0);
    const [statusFilterRequest, setStatusFilterRequest] = useState<StatusFilter | null>(null);
    const clearStatusFilterRequest = useCallback(() => setStatusFilterRequest(null), []);
    // Settles the open install prompt: the administrator's organizations choice, or null when it is cancelled.
    const pendingInstallRef = useRef<((allowOrganizations: boolean | null) => void) | null>(null);

    useEffect(() => {
        Promise.all([api.getAbout(), vspc.getVspcVersion()])
            .then(([info, version]) => {
                setAbout(info);
                setVspcVersion(version);
            })
            .catch(e => setError(getErrorMessage(e)));
    }, [api, vspc]);

    const load = useCallback(async (refresh: boolean): Promise<PluginRow[]> => {
        const [view, installed] = await Promise.all([
            refresh ? api.refreshCatalog() : api.getCatalog(),
            vspc.getInstalledPlugins().then(
                (plugins) => {
                    setVspcError(null);
                    return plugins;
                },
                (e) => {
                    setVspcError(format(lang.VSPC_PLUGINS_UNAVAILABLE, getErrorMessage(e)));
                    return [] as InstalledPlugin[];
                },
            ),
        ]);
        setCatalog(view);
        const rows = buildPluginRows(view.plugins, installed, about?.pluginId);
        setUpdateCount(rows.filter(hasUpdate).length);
        return rows;
    }, [api, vspc, about, lang]);

    const reload = () => setListKey(key => key + 1);

    const confirm = (message: string) => notificationService.confirm(lang.PLUGINS, message).then(isYes);

    const run = async (action: AuditAction, row: PluginRow, version: string | undefined, work: (onStep: (step: OperationStep) => void) => Promise<'done' | 'timeout'>) => {
        const titles: Record<AuditAction, string> = { Install: lang.INSTALL, Update: lang.UPDATE, Remove: lang.REMOVE };
        const fromVersion = row.installed?.version;
        const title = `${titles[action]}: ${row.name}`;
        // Kept here as well as in state, so a failure can record the stages it went through.
        let current: RunningOperation = { pluginId: row.pluginId, title, status: '', detail: '', log: [] };
        const recordProblem = (outcome: FinishedOperation['outcome'], message: string) => setProblems(all => ({
            ...all,
            [row.pluginId]: { pluginId: row.pluginId, title, action: titles[action], outcome, message, log: current.log, finishedAt: new Date() },
        }));
        setProblems(({ [row.pluginId]: _previous, ...others }) => others);
        setOperation(current);
        try {
            const outcome = await work((step) => {
                current = advance(current, step);
                setOperation(current);
            });
            const timeoutMessage = outcome === 'timeout'
                ? format(action === 'Remove' ? lang.REMOVE_TIMEOUT : lang.INSTALL_TIMEOUT, row.name, version)
                : undefined;
            api.audit({ action, pluginId: row.pluginId, name: row.name, version, fromVersion, succeeded: outcome === 'done', message: timeoutMessage });
            setOperation(null);
            if (outcome === 'done' && row.isSelf && action !== 'Remove') {
                // The page was served by the old version of this plugin.
                window.location.reload();
                return;
            }
            // A finished operation needs no popup: the Status column shows the result once the list reloads. Only an
            // operation VSPC hasn't finished in time, or a failure (below), is reported.
            if (timeoutMessage) {
                recordProblem('timeout', timeoutMessage);
                await notificationService.warning(lang.PLUGINS, timeoutMessage);
            }
        } catch (e) {
            const message = getErrorMessage(e);
            api.audit({ action, pluginId: row.pluginId, name: row.name, version, fromVersion, succeeded: false, message });
            recordProblem('failed', message);
            setOperation(null);
            await notificationService.error(lang.PLUGINS, format(lang.OPERATION_FAILED, titles[action], message));
        } finally {
            reload();
        }
    };

    const [installPrompt, installPromptActions] = useModal<string>({
        onClose: () => {
            pendingInstallRef.current?.(null);
            pendingInstallRef.current = null;
        },
        render: ({ data, deactivate }) => (data
            ? (
                <InstallConfirmDialog
                    question={data}
                    onInstall={(allow) => {
                        pendingInstallRef.current?.(allow);
                        pendingInstallRef.current = null;
                        deactivate();
                    }}
                    deactivate={deactivate}
                />
            )
            : <></>),
    });

    const askInstall = (question: string) => new Promise<boolean | null>((resolve) => {
        pendingInstallRef.current = resolve;
        installPromptActions.activate(question);
    });

    const install = async (row: PluginRow, release: PluginRelease) => {
        const installedVersion = row.installed?.version;
        let question: string;
        if (!installedVersion) {
            question = format(lang.CONFIRM_INSTALL, row.name, release.version);
        } else if (compareVersions(release.version, installedVersion) < 0) {
            question = format(lang.CONFIRM_DOWNGRADE, row.name, release.version, installedVersion);
        } else if (row.isSelf) {
            question = format(lang.CONFIRM_SELF_UPDATE, installedVersion, release.version);
        } else {
            question = format(lang.CONFIRM_UPDATE, row.name, installedVersion, release.version);
        }
        let allowOrganizations: boolean;
        if (installedVersion) {
            if (!await confirm(question)) {
                return;
            }
            // An update keeps the plugin's current setting from Configuration > Catalog > Plugin Settings.
            allowOrganizations = row.installed?.organizationPermissionRules?.organizationsAreAllowedByDefault ?? false;
        } else {
            const choice = await askInstall(question);
            if (choice === null) {
                return;
            }
            allowOrganizations = choice;
        }
        if (row.minVspcVersion && vspcVersion && compareVersions(vspcVersion, row.minVspcVersion) < 0
            && !await confirm(format(lang.VSPC_TOO_OLD, row.name, row.minVspcVersion, vspcVersion))) {
            return;
        }

        await run(installedVersion ? 'Update' : 'Install', row, release.version,
            onStep => installRelease({ api, vspc, lang, onStep }, row, release, allowOrganizations));
    };

    const latestRelease = (row: PluginRow) => row.releases.find(r => r.version === row.latestVersion);

    const remove = async (row: PluginRow) => {
        if (row.isSelf) {
            await notificationService.info(lang.PLUGINS, lang.CANNOT_REMOVE_SELF);
            return;
        }
        if (!await confirm(format(lang.CONFIRM_REMOVE, row.name))) {
            return;
        }
        await run('Remove', row, row.installed?.version, onStep => removePlugin({ api, vspc, lang, onStep }, row));
    };

    const [details, detailsActions] = useModal<PluginRow>({
        render: ({ data, deactivate }) => (data
            ? <PluginDetailsDialog row={data} busy={!!operation} onInstall={(row, release) => { install(row, release); }} deactivate={deactivate} />
            : <></>),
    });

    const dismissProblem = (pluginId: string) => setProblems(({ [pluginId]: _dismissed, ...others }) => others);

    // Opened from the Status column: the running operation's progress, or why the plugin's last operation failed.
    // Closing it doesn't stop anything.
    const [progress, progressActions] = useModal<string>({
        onClose: () => setProgressPluginId(null),
        render: ({ deactivate }) => {
            const running = operation && operation.pluginId === progressPluginId ? operation : null;
            const problem = !running && progressPluginId ? problems[progressPluginId] : undefined;
            if (!running && !problem) {
                return <></>;
            }
            const log = running?.log ?? problem!.log;
            const stepIcon = (current: boolean) => {
                if (!current) {
                    return <StatusIcon status={STATUSES.success} size={ICON_SIZES.m} />;
                }
                if (running) {
                    return <Spinner size={16} />;
                }
                return <StatusIcon status={problem!.outcome === 'failed' ? STATUSES.error : STATUSES.warning} size={ICON_SIZES.m} />;
            };
            return (
                <VspcDialog
                    header={running?.title ?? problem!.title}
                    onRequestClose={deactivate}
                    actions={[
                        ...(problem
                            ? [{ text: lang.DISMISS, onClick: () => { dismissProblem(problem.pluginId); deactivate(); }, view: ACTION_VIEW.secondary }]
                            : []),
                        { text: lang.CLOSE, onClick: deactivate, view: ACTION_VIEW.secondary },
                    ]}
                    size={{ width: '600px', height: DIALOG_SIZE.auto }}
                >
                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                        {problem && log.length > 0 && (
                            <Text>{problem.outcome === 'failed' ? lang.PROBLEM_FAILED : lang.PROBLEM_TIMEOUT}</Text>
                        )}
                        {log.map((entry, index) => {
                            const current = index === log.length - 1;
                            return (
                                <StackView key={entry.phase} direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                                    {stepIcon(current)}
                                    <Text view={TEXT_VIEW.secondary}>{entry.startedAt.toLocaleTimeString()}</Text>
                                    <Text view={current ? undefined : TEXT_VIEW.secondary}>{entry.detail}</Text>
                                </StackView>
                            );
                        })}
                        {problem && (
                            <Text view={problem.outcome === 'failed' ? TEXT_VIEW.error : undefined}>{problem.message}</Text>
                        )}
                        {problem && (
                            <Text view={TEXT_VIEW.secondary}>{problem.finishedAt.toLocaleString()}</Text>
                        )}
                        {running && <Text view={TEXT_VIEW.secondary}>{lang.PROGRESS_HINT}</Text>}
                    </StackView>
                </VspcDialog>
            );
        },
    });
    const { activate: showProgress, deactivate: hideProgress, isActive: progressShown } = progressActions;
    // A box whose operation finished without a problem has nothing left to show; one that failed now shows why.
    useEffect(() => {
        if (progressShown && progressPluginId && operation?.pluginId !== progressPluginId && !problems[progressPluginId]) {
            hideProgress();
        }
    }, [operation, problems, progressPluginId, progressShown, hideProgress]);
    const operationStatus = useMemo<OperationStatusValue>(
        () => ({
            operation,
            problems,
            openProgress: (pluginId: string) => {
                setProgressPluginId(pluginId);
                showProgress(pluginId);
            },
        }),
        [operation, problems, showProgress],
    );

    if (error) {
        return (
            <StackView direction={STACK_DIRECTION.column} style={pageStyle}>
                <Text view={TEXT_VIEW.error}>{error}</Text>
            </StackView>
        );
    }

    if (!about) {
        return <PortalSpinner />;
    }

    return (
        <div style={pageStyle}>
            {(catalog?.warnings.length || vspcError) && (
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                    {vspcError && <Text view={TEXT_VIEW.error}>{vspcError}</Text>}
                    {/* A warning's second line, if any, says what to check. */}
                    {catalog?.warnings.flatMap(warning => warning.split('\n')).map((line, index) => (
                        <Text key={`${index}-${line}`} view={TEXT_VIEW.error}>{line}</Text>
                    ))}
                </StackView>
            )}
            {updateCount > 0 && (
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                    <StatusIcon status={STATUSES.warning} size={ICON_SIZES.m} />
                    <Text>{updateCount === 1 ? lang.UPDATES_AVAILABLE_ONE : format(lang.UPDATES_AVAILABLE_MANY, updateCount)}</Text>
                    <LinkButton onClick={() => setStatusFilterRequest('updates')}>{lang.SHOW_UPDATES}</LinkButton>
                </StackView>
            )}
            <div style={{ flex: 1, minHeight: 0 }}>
                <OperationStatusContext.Provider value={operationStatus}>
                    <PluginList
                        key={listKey}
                        load={load}
                        busy={!!operation}
                        onInstall={(row) => { const release = latestRelease(row); if (release) { install(row, release); } }}
                        onUpdate={(row) => { const release = latestRelease(row); if (release) { install(row, release); } }}
                        onRemove={(row) => { remove(row); }}
                        onDetails={row => detailsActions.activate(row)}
                        statusFilterRequest={statusFilterRequest}
                        onStatusFilterApplied={clearStatusFilterRequest}
                    />
                </OperationStatusContext.Provider>
            </div>
            {catalog && (
                <Text view={TEXT_VIEW.secondary}>
                    {format(lang.CATALOG_SOURCE, catalog.fromFallback ? lang.CATALOG_FALLBACK : catalog.source, formatDateTime(catalog.fetchedUtc))}
                </Text>
            )}
            {details}
            {installPrompt}
            {progress}
        </div>
    );
};
