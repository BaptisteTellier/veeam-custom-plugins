/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';
import { getPortalHomeUrl } from '@veeam-vspc/shared/vspc/helpers';
import { CompanyPrefixes } from '@veeam-vspc/shared/vspc/enums';
import { UserRole } from '@veeam-vspc/shared/vspc/models/web-ui';

import { PluginManagerLogo } from '../../views/components/PluginManagerLogo';

import type { PluginCoreModuleConfig } from '@veeam-vspc/shared/vspc/core-modules';
import type { VeeamVspcProductPrefixes } from '@veeam-vspc/shared/vspc/enums';

import type { enLocale } from '../languages';

export const coreModuleConfig: PluginCoreModuleConfig = {
    restPrefix: '/api/v3',
    baseUrl: '/uiapi',
    companyPrefix: CompanyPrefixes.VeeamVspc,
    productPrefix: 'PluginManager' as VeeamVspcProductPrefixes,
    getLoginPath: (returnUrl?: string) => getPortalHomeUrl('/config/plugins')(returnUrl),
    configuratorConfig: {
        // Only Portal Administrators can open the plugin; the service enforces the same rule on every API call.
        allRolesPaths: {
            [UserRole.PortalAdministrator]: () => (
                import('../user-roles/configs/portal-administrator.config').then(file => file.portalAdministratorRoleConfig)
            ),
        },
    },
    langConfig: {
        allLangPaths: {
            en: (): Promise<typeof enLocale> => import('../languages/locales/en.locale').then(file => file.enLocale),
        },
    },
    fileTransportConfig: {
        authorizationCodeProps: {
            queryKey: 'x-authorization-code',
        },
    },
    defaultAppData: {
        // The plugin's own icon in the top bar instead of the VSPC product logo.
        portalLogo: <PluginManagerLogo />,
        fixedPortalName: 'Plugin Manager',
        defaultPortalName: 'Plugin Manager',
    },
    isDevPanelAllowedInDevMode: false,
};
