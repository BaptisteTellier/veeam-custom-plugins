/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';
import { Icon } from '@veeam-vspc/shared/components';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';
import { List, Settings } from '@veeam-vspc/shared/icons';

import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';

import { RouteIds } from '../../enums';
import { PluginsPage } from 'views/pages/PluginsPage';
import { SettingsPage } from 'views/pages/SettingsPage';

import type { PluginManagerLang } from '../../languages';

export const PluginsPageRoute = {
    path: '',
    exact: true,
    index: true,
    component: PluginsPage,
    navIcon: () => <Icon src={<List />} />,
    level: RouteLevels.NavMenuItem,
    navNameKey: 'PLUGINS' as PluginManagerLang['PLUGINS'],
};

export const SettingsPageRoute = {
    path: 'settings',
    component: SettingsPage,
    navIcon: () => <Icon src={<Settings />} />,
    level: RouteLevels.NavMenuItem,
    navNameKey: 'SETTINGS' as PluginManagerLang['SETTINGS'],
};

export const allRoutes: Record<RouteIds, VspcAppRouteItem> = {
    [RouteIds.Plugins]: PluginsPageRoute,
    [RouteIds.Settings]: SettingsPageRoute,
};
