/**
 * Copyright © Veeam Software Group GmbH.
 */

import type { CSSProperties } from 'react';

// Same gutter as the content of VSPC's own pages.
export const pageStyle: CSSProperties = { padding: '0 16px 16px', height: '100%', boxSizing: 'border-box', display: 'flex', flexDirection: 'column', gap: 8 };

export const fieldLabelStyle: CSSProperties = { minWidth: 160 };

/** Keeps a grid cell on one line; the full text goes in a title tooltip. */
export const singleLineCellStyle: CSSProperties = {
    display: 'block',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    minWidth: 0,
};

/** The box around a release's notes. */
export const notesStyle: CSSProperties = {
    border: '1px solid rgba(128, 128, 128, 0.35)',
    borderRadius: 4,
    padding: 8,
    maxHeight: 280,
    overflow: 'auto',
    overflowWrap: 'anywhere',
};
