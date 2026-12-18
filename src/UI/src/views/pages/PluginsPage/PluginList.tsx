/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { createContext, useContext, useEffect, useMemo } from 'react';
import {
    ComboboxKit,
    Grid,
    GridSortDirections,
    LinkButton,
    Search,
    SortingMode,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    STATUSES,
    StatusIcon,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    toolbarItemDecorators,
    useGlobalLang,
    useGridApi,
} from '@veeam-vspc/shared/components';
import { Spinner } from '@veeam/components';
import { ArrowDownload, ArrowSyncCircle, ArrowUpCircle, Delete, ICON_SIZES, InfoCircle, Link } from '@veeam-vspc/shared/icons';

import type { GridColumnProps, ToolbarItem, ToolbarPayload } from '@veeam-vspc/shared/components';
import type { PluginManagerLang } from 'configs/languages';

import { compareVersions, format, formatDate, hasUpdate } from 'core';
import { describeStatus, matchesFilter } from './plugin-status';
import { useOperationStatus } from './operation-status';
import { singleLineCellStyle } from './styles';

import type { PluginRow } from 'core';
import type { StatusFilter } from './plugin-status';

export interface PluginListFilter {
    search?: string;
    status?: StatusFilter;
}

export interface PluginListProps {
    /** Loads the rows; refresh asks the plugin service to read the catalog and releases from GitHub again. */
    load: (refresh: boolean) => Promise<PluginRow[]>;
    busy: boolean;
    onInstall: (row: PluginRow) => void;
    onUpdate: (row: PluginRow) => void;
    onRemove: (row: PluginRow) => void;
    onDetails: (row: PluginRow) => void;
    /** A status filter for the list to apply, for example from the updates notice above it. */
    statusFilterRequest?: StatusFilter | null;
    /** Called once the requested filter is applied, so the request isn't applied again when the list reloads. */
    onStatusFilterApplied?: () => void;
}

const selectedRow = (payload: ToolbarPayload): PluginRow | undefined => (payload.selectedItems?.[0] as unknown as PluginRow | undefined);

/** Disables a toolbar item unless exactly one row is selected and it satisfies the predicate. */
const allowWhen = (predicate: (row: PluginRow) => boolean) =>
    (payload: ToolbarPayload) => {
        const row = selectedRow(payload);
        return { disabled: (payload.selectedItems?.length ?? 0) !== 1 || !row || !predicate(row) };
    };

const statusSorter = (row: PluginRow): number => ['UpdateAvailable', 'Disabled', 'Installed', 'NewerThanCatalog', 'NotInstalled', 'NoReleases'].indexOf(row.status);

/** The Status cell: the plugin's state, or while it is being installed, updated or removed, a link to the progress box. */
const StatusCell: React.FC<{ row: PluginRow; }> = ({ row }) => {
    const lang = useGlobalLang<PluginManagerLang>();
    const { operation, problems, openProgress } = useOperationStatus();

    if (operation?.pluginId === row.pluginId) {
        return (
            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center} style={{ minWidth: 0 }}>
                <Spinner size={16} />
                <LinkButton truncate tooltip={operation.detail} onClick={() => openProgress(row.pluginId)}>{operation.status}</LinkButton>
            </StackView>
        );
    }

    const problem = problems[row.pluginId];
    if (problem) {
        return (
            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center} style={{ minWidth: 0 }}>
                <StatusIcon status={problem.outcome === 'failed' ? STATUSES.error : STATUSES.warning} size={ICON_SIZES.m} />
                <LinkButton truncate tooltip={problem.message} onClick={() => openProgress(row.pluginId)}>
                    {format(problem.outcome === 'failed' ? lang.OP_FAILED : lang.OP_TIMEOUT, problem.action)}
                </LinkButton>
            </StackView>
        );
    }

    const { status, text } = describeStatus(row, lang);
    return (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center} style={{ minWidth: 0 }}>
            <StatusIcon status={status} size={ICON_SIZES.m} />
            <span style={singleLineCellStyle} title={row.releasesError ?? text}>{text}</span>
        </StackView>
    );
};

/** Available to all organizations, then not, then not installed or unknown. */
const allOrganizationsSorter = (row: PluginRow): number => {
    const allowed = row.installed?.organizationPermissionRules?.organizationsAreAllowedByDefault;
    return allowed === true ? 0 : allowed === false ? 1 : 2;
};

// Carries a status filter request to the filter toolbar inside the grid, whether or not the grid re-renders its toolbars.
const FilterRequestContext = createContext<{ request?: StatusFilter | null; onApplied?: () => void; }>({});

const FilterToolbar: React.FC = () => {
    const lang = useGlobalLang<PluginManagerLang>();
    const gridApi = useGridApi<PluginRow, unknown, PluginListFilter>();
    const { request, onApplied } = useContext(FilterRequestContext);

    useEffect(() => {
        if (request && gridApi) {
            gridApi.applyFilters({ status: request });
            onApplied?.();
        }
    }, [request, gridApi, onApplied]);
    const options: { value: StatusFilter; text: string; }[] = [
        { value: 'all', text: lang.FILTER_ALL },
        { value: 'installed', text: lang.FILTER_INSTALLED },
        { value: 'updates', text: lang.FILTER_UPDATES },
        { value: 'notInstalled', text: lang.FILTER_NOT_INSTALLED },
    ];

    return (
        <Toolbar
            items={[
                { type: TOOLBAR_ITEM_TYPE.customControl, render: () => <Search name={'search'} placeholder={lang.SEARCH_PLUGIN} /> },
                {
                    type: TOOLBAR_ITEM_TYPE.customControl,
                    render: () => (
                        <ComboboxKit
                            data={options}
                            value={(gridApi?.filters?.status as StatusFilter) ?? 'all'}
                            valueGetter={option => option.value}
                            textGetter={option => option.text}
                            onChange={value => gridApi?.applyFilters({ status: value ?? 'all' })}
                            size='200px'
                        />
                    ),
                },
            ]}
        />
    );
};

const ActionToolbar: React.FC<PluginListProps & { onRefresh: () => void; }> = ({ busy, onInstall, onUpdate, onRemove, onDetails, onRefresh }) => {
    const lang = useGlobalLang<PluginManagerLang>();
    const gridApi = useGridApi<PluginRow, unknown, PluginListFilter>();
    const selected = () => (gridApi?.selected?.[0] as PluginRow);
    const notBusy = () => ({ disabled: busy });
    const single = toolbarItemDecorators.disallowWithoutSingleSelection();

    const items: ToolbarItem[] = [
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <ArrowDownload />,
            text: lang.INSTALL,
            decorators: [notBusy, allowWhen(row => !row.installed && !!row.latestVersion)],
            onClick: () => onInstall(selected()),
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <ArrowUpCircle />,
            text: lang.UPDATE,
            decorators: [notBusy, allowWhen(hasUpdate)],
            onClick: () => onUpdate(selected()),
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <Delete />,
            text: lang.REMOVE,
            // Plugin Manager can't remove itself, so Remove is greyed out when it is selected.
            decorators: [notBusy, allowWhen(row => !!row.installed && !row.isSelf)],
            onClick: () => onRemove(selected()),
        },
        { type: TOOLBAR_ITEM_TYPE.separator },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <InfoCircle />, text: lang.DETAILS, decorators: [single], onClick: () => onDetails(selected()) },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <Link />,
            text: lang.OPEN_REPOSITORY,
            decorators: [single],
            onClick: () => window.open(selected().repositoryUrl, '_blank', 'noopener,noreferrer'),
        },
        { type: TOOLBAR_ITEM_TYPE.separator },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <ArrowSyncCircle />,
            text: lang.REFRESH,
            decorators: [notBusy],
            onClick: () => {
                onRefresh();
                gridApi?.reloadGrid(true);
            },
        },
    ];

    return <Toolbar items={items} />;
};

export const PluginList: React.FC<PluginListProps> = (props) => {
    const lang = useGlobalLang<PluginManagerLang>();
    // Set by the Refresh button: the next load asks the plugin service to read GitHub again instead of its cache.
    const refreshNext = React.useRef(false);

    const columns = useMemo<GridColumnProps<PluginRow>[]>(() => [
        {
            id: 'name',
            title: lang.NAME,
            cell: row => (
                <LinkButton truncate tooltip={row.description} onClick={() => props.onDetails(row)}>
                    {row.isSelf ? `${row.name} (${lang.THIS_PLUGIN})` : row.name}
                </LinkButton>
            ),
            sorterFn: (a, b) => a.name.localeCompare(b.name),
            minWidth: 180,
        },
        {
            id: 'description',
            title: lang.DESCRIPTION,
            cell: row => <span style={singleLineCellStyle} title={row.description}>{row.description}</span>,
            isSortable: false,
            minWidth: 260,
        },
        { id: 'author', title: lang.AUTHOR, cell: row => row.author, sorterFn: (a, b) => a.author.localeCompare(b.author), minWidth: 140 },
        {
            id: 'status',
            title: lang.STATUS,
            cell: row => <StatusCell row={row} />,
            sorterFn: (a, b) => statusSorter(a) - statusSorter(b),
            minWidth: 170,
        },
        {
            id: 'installedVersion',
            title: lang.INSTALLED_VERSION,
            cell: row => row.installed?.version ?? null,
            defaultValue: '—',
            sorterFn: (a, b) => compareVersions(a.installed?.version, b.installed?.version),
            width: 110,
        },
        {
            id: 'latestVersion',
            title: lang.LATEST_VERSION,
            cell: row => row.latestVersion ?? null,
            defaultValue: '—',
            sorterFn: (a, b) => compareVersions(a.latestVersion, b.latestVersion),
            width: 110,
        },
        {
            id: 'released',
            title: lang.RELEASED,
            cell: row => formatDate(row.releases[0]?.publishedUtc) || null,
            defaultValue: '—',
            sorterFn: (a, b) => (a.releases[0]?.publishedUtc ?? '').localeCompare(b.releases[0]?.publishedUtc ?? ''),
            width: 130,
        },
        { id: 'tags', title: lang.TAGS, cell: row => row.tags.join(', ') || null, defaultValue: '—', isSortable: false, hidden: true },
        { id: 'repository', title: lang.REPOSITORY, cell: row => row.repository, sorterFn: (a, b) => a.repository.localeCompare(b.repository), hidden: true },
        {
            // Only VSPC versions that report organization rules for plugins fill this in.
            id: 'allOrganizations',
            title: lang.ALL_ORGANIZATIONS,
            cell: (row) => {
                const allowed = row.installed?.organizationPermissionRules?.organizationsAreAllowedByDefault;
                return allowed === undefined ? null : allowed ? lang.YES : lang.NO;
            },
            defaultValue: '—',
            sorterFn: (a, b) => allOrganizationsSorter(a) - allOrganizationsSorter(b),
            hidden: true,
        },
        {
            id: 'serviceHttpPort',
            title: lang.PORT,
            cell: row => String(row.serviceHttpPort),
            sorterFn: (a, b) => a.serviceHttpPort - b.serviceHttpPort,
            hidden: true,
        },
    ], [lang, props.onDetails]);

    const filterRequest = useMemo(
        () => ({ request: props.statusFilterRequest, onApplied: props.onStatusFilterApplied }),
        [props.statusFilterRequest, props.onStatusFilterApplied],
    );

    return (
        <FilterRequestContext.Provider value={filterRequest}>
            <Grid<PluginRow, unknown, PluginListFilter>
                stateId={'PluginManager.Plugins'}
                style={{ height: '100%' }}
                columns={columns}
                data={({ filter }) => {
                    const refresh = refreshNext.current;
                    refreshNext.current = false;
                    return props.load(refresh).then((rows) => {
                        const matching = rows.filter(row => matchesFilter(row, filter?.search, filter?.status));
                        return { data: matching, meta: { pagingInfo: { total: matching.length, count: matching.length, offset: 0 } } };
                    });
                }}
                sortingMode={SortingMode.Local}
                initialState={{ sort: { key: 'name', direction: GridSortDirections.Asc } }}
                selection={{ field: 'pluginId', checkbox: false, multiple: false }}
                disablePagination
                toggleable
                resizable
                defaultColumnMinWidth={90}
                texts={{ empty: lang.NO_PLUGINS }}
                toolbars={[
                    () => <FilterToolbar />,
                    () => <ActionToolbar {...props} onRefresh={() => { refreshNext.current = true; }} />,
                ]}
            />
        </FilterRequestContext.Provider>
    );
};
