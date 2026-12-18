/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useState } from 'react';
import {
    BoxBorderRadius,
    BoxWidth,
    Button,
    BUTTON_VIEW,
    CheckboxKit,
    ContentBox,
    PasswordInputKit,
    PortalSpinner,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_SIZE,
    TEXT_VIEW,
    TEXT_WEIGHT,
    TextInputKit,
    useGlobalLang,
    useGlobalServices,
} from '@veeam-vspc/shared/components';
import { Delete, Save } from '@veeam-vspc/shared/icons';

import type { PluginManagerLang } from 'configs/languages';

import { format, getErrorMessage, usePluginManagerApi } from 'core';

import type { PluginManagerSettings, PluginManagerSettingsInput } from 'core';

const pageStyle: React.CSSProperties = { padding: '0 16px 16px' };
const fieldLabelStyle: React.CSSProperties = { minWidth: 180, paddingTop: 8 };

const Row: React.FC<{ label: string; children: React.ReactNode; hint?: string; }> = ({ label, children, hint }) => (
    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.start}>
        <div style={fieldLabelStyle}><Text>{`${label}:`}</Text></div>
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs} style={{ minWidth: 0 }}>
            {children}
            {hint && <Text view={TEXT_VIEW.secondary}>{hint}</Text>}
        </StackView>
    </StackView>
);

const Section: React.FC<{ title: string; description?: string; children: React.ReactNode; }> = ({ title, description, children }) => (
    <ContentBox borderRadius={BoxBorderRadius.L} width={BoxWidth.Full}>
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
            <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>{title}</Text>
            {/* Each line of the description is its own paragraph. */}
            {description?.split('\n').map(line => <Text key={line} view={TEXT_VIEW.secondary}>{line}</Text>)}
            {children}
        </StackView>
    </ContentBox>
);

export const SettingsPage: React.FC = () => {
    const lang = useGlobalLang<PluginManagerLang>();
    const { notificationService } = useGlobalServices();
    const api = usePluginManagerApi();

    const [settings, setSettings] = useState<PluginManagerSettings | null>(null);
    const [catalogUrl, setCatalogUrl] = useState('');
    const [includePrereleases, setIncludePrereleases] = useState(false);
    const [token, setToken] = useState('');
    const [busy, setBusy] = useState(false);

    const apply = (loaded: PluginManagerSettings) => {
        setSettings(loaded);
        setCatalogUrl(loaded.catalogUrlOverride ?? '');
        setIncludePrereleases(loaded.includePrereleases);
        setToken('');
    };

    useEffect(() => {
        api.getSettings().then(apply).catch(e => notificationService.error(null, getErrorMessage(e)));
    }, [api]);

    const save = (clearGitHubToken = false) => {
        const input: PluginManagerSettingsInput = {
            catalogUrl: catalogUrl.trim() || null,
            includePrereleases,
            gitHubToken: token.trim() || null,
            clearGitHubToken,
        };
        setBusy(true);
        api.saveSettings(input)
            .then((saved) => {
                apply(saved);
                notificationService.success(lang.SETTINGS, lang.SETTINGS_SAVED);
            })
            .catch(e => notificationService.error(lang.SETTINGS, getErrorMessage(e)))
            .finally(() => setBusy(false));
    };

    const clearToken = () => notificationService.confirm(lang.CLEAR_TOKEN, lang.CLEAR_TOKEN_CONFIRM)
        .then(button => (String(button) === 'Yes' ? save(true) : undefined));

    if (!settings) {
        return <PortalSpinner />;
    }

    // Compared as they would be saved, so whitespace alone doesn't count as a change.
    const hasChanges = catalogUrl.trim() !== (settings.catalogUrlOverride ?? '').trim()
        || includePrereleases !== settings.includePrereleases
        || token.trim() !== '';

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.l} style={pageStyle}>
            <Section title={lang.CATALOG_SETTINGS} description={lang.CATALOG_SETTINGS_DESCRIPTION}>
                <Row label={lang.CATALOG_URL} hint={format(lang.CATALOG_URL_HINT, settings.defaultCatalogUrl)}>
                    <TextInputKit value={catalogUrl} onChange={setCatalogUrl} placeholder={settings.defaultCatalogUrl} size='640px' />
                </Row>
                <Row label={lang.INCLUDE_PRERELEASES} hint={lang.INCLUDE_PRERELEASES_HINT}>
                    <div style={{ paddingTop: 8 }}>
                        <CheckboxKit checked={includePrereleases} onChange={setIncludePrereleases}>{lang.INCLUDE_PRERELEASES}</CheckboxKit>
                    </div>
                </Row>
            </Section>

            <Section title={lang.GITHUB_SETTINGS} description={lang.GITHUB_SETTINGS_DESCRIPTION}>
                <Row label={lang.GITHUB_TOKEN}>
                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                        <PasswordInputKit
                            value={token}
                            onChange={setToken}
                            placeholder={settings.gitHubTokenSet ? lang.TOKEN_SAVED : lang.TOKEN_NONE}
                            autocomplete='new-password'
                            hasEye
                            size='420px'
                        />
                        {settings.gitHubTokenSet && (
                            <Button ui={BUTTON_VIEW.tertiary} iconBefore={<Delete />} disabled={busy} onClick={clearToken}>{lang.CLEAR_TOKEN}</Button>
                        )}
                    </StackView>
                </Row>
            </Section>

            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m}>
                <Button ui={BUTTON_VIEW.primary} iconBefore={<Save />} disabled={busy || !hasChanges} onClick={() => save()}>{lang.SAVE}</Button>
            </StackView>

            {busy && <PortalSpinner delayTime={300} />}
        </StackView>
    );
};
