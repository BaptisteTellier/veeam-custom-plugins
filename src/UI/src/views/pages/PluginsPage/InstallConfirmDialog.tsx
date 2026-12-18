/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    ACTION_VIEW,
    CheckboxKit,
    DIALOG_SIZE,
    StackView,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_VIEW,
    useGlobalLang,
    VspcDialog,
} from '@veeam-vspc/shared/components';

import type { PluginManagerLang } from 'configs/languages';

export interface InstallConfirmDialogProps {
    question: string;
    /** Called with the administrator's choice when Install is clicked. */
    onInstall: (allowToOrganizationsByDefault: boolean) => void;
    deactivate: () => void;
}

/** Confirms a new install and asks whether every organization may use the plugin, as VSPC's own upload does. */
export const InstallConfirmDialog: React.FC<InstallConfirmDialogProps> = ({ question, onInstall, deactivate }) => {
    const lang = useGlobalLang<PluginManagerLang>();
    const [allowOrganizations, setAllowOrganizations] = useState(false);

    return (
        <VspcDialog
            header={lang.INSTALL}
            onRequestClose={deactivate}
            actions={[
                { text: lang.INSTALL, view: ACTION_VIEW.primary, onClick: () => onInstall(allowOrganizations) },
                { text: lang.CANCEL, view: ACTION_VIEW.secondary, onClick: deactivate },
            ]}
            size={{ width: '520px', height: DIALOG_SIZE.auto }}
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                <Text>{question}</Text>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                    <CheckboxKit checked={allowOrganizations} onChange={setAllowOrganizations}>{lang.ALLOW_ORGANIZATIONS}</CheckboxKit>
                    <div style={{ paddingLeft: 24 }}><Text view={TEXT_VIEW.secondary}>{lang.ALLOW_ORGANIZATIONS_HINT}</Text></div>
                </StackView>
            </StackView>
        </VspcDialog>
    );
};
