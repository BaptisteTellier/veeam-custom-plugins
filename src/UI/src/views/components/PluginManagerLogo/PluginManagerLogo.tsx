/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';

export interface PluginManagerLogoProps {
    /**
     * Width and height: pixels, or '100%' to fill an Icon wrapper. 32 matches ICON_SIZES.xl used for the VSPC product
     * logo in the top bar.
     */
    size?: number | string;
}

// The Plugin Manager icon: a grey (#687075) catalog card whose rows are marked installed, update available (Veeam
// green) and not installed. It is the same image as public/favicon.png, inlined so the UI bundle needs no image loader.
const pluginIcon = 'data:image/png;base64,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';

/**
 * The Plugin Manager icon, for the portal top bar. It is drawn in its own colours (grey, white
 * and Veeam green), so it doesn't follow the surrounding text colour.
 */
export const PluginManagerLogo: React.FC<PluginManagerLogoProps> = ({ size = 32 }) => (
    <img
        src={pluginIcon}
        alt='Plugin Manager'
        draggable={false}
        style={{
            display: 'inline-block',
            width: size,
            height: size,
            minWidth: size,
            objectFit: 'contain',
        }}
    />
);
