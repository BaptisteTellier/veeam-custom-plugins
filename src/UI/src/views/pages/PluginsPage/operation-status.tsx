/**
 * Copyright © Veeam Software Group GmbH.
 */

import { createContext, useContext } from 'react';

import type { OperationPhase } from 'core';

/** One stage of a running operation, as the progress box lists it. */
export interface OperationLogEntry {
    phase: OperationPhase;
    detail: string;
    startedAt: Date;
}

/** The install, update or removal in progress. Only one runs at a time. */
export interface RunningOperation {
    pluginId: string;
    title: string;
    /** Short status for the Status column, for example "Uploading… 40%". */
    status: string;
    /** Full text of the current stage. */
    detail: string;
    log: OperationLogEntry[];
}

/** An operation that failed, or that VSPC hadn't finished in time, kept so its Status cell can explain why. */
export interface FinishedOperation {
    pluginId: string;
    title: string;
    /** The action alone, for example "Install", for the Status column. */
    action: string;
    outcome: 'failed' | 'timeout';
    /** Why it failed, or what to check after a timeout. */
    message: string;
    /** The stages it went through; the last is where it stopped. */
    log: OperationLogEntry[];
    finishedAt: Date;
}

export interface OperationStatusValue {
    operation: RunningOperation | null;
    /** Failed and timed-out operations by plugin ID, until the plugin's next operation or a dismissal. */
    problems: Record<string, FinishedOperation>;
    /** Opens the progress box for the plugin: its running operation, or its last failed one. */
    openProgress: (pluginId: string) => void;
}

/** Lets the Status cells show operations without rebuilding the grid's columns on every step. */
export const OperationStatusContext = createContext<OperationStatusValue>({ operation: null, problems: {}, openProgress: () => undefined });

export const useOperationStatus = (): OperationStatusValue => useContext(OperationStatusContext);
