/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useMemo } from 'react';

import { parseMarkdown } from 'core';

import type { MarkdownBlock, MarkdownInline } from 'core';

import { notesStyle } from './styles';

// Sizes relative to the dialog's text, so the notes don't outweigh the dialog's own headings.
const headingSizes = ['1.25em', '1.15em', '1.05em', '1em', '1em', '1em'];

const blockMargin: React.CSSProperties = { margin: '0 0 8px' };

const codeStyle: React.CSSProperties = {
    fontFamily: 'Consolas, Menlo, monospace',
    fontSize: '0.92em',
    background: 'rgba(128, 128, 128, 0.15)',
    borderRadius: 3,
    padding: '1px 4px',
};

const renderInline = (nodes: MarkdownInline[]): React.ReactNode[] => nodes.map((node, index) => {
    switch (node.type) {
        case 'text':
            return node.text;
        case 'break':
            return <br key={index} />;
        case 'code':
            return <code key={index} style={codeStyle}>{node.text}</code>;
        case 'strong':
            return <strong key={index}>{renderInline(node.children)}</strong>;
        case 'em':
            return <em key={index}>{renderInline(node.children)}</em>;
        case 'strike':
            return <s key={index}>{renderInline(node.children)}</s>;
        case 'link':
            return <a key={index} href={node.href} target='_blank' rel='noopener noreferrer nofollow'>{renderInline(node.children)}</a>;
    }
});

const renderBlocks = (blocks: MarkdownBlock[]): React.ReactNode[] => blocks.map((block, index) => {
    switch (block.type) {
        case 'heading':
            return (
                <div key={index} role='heading' aria-level={block.level} style={{ ...blockMargin, fontWeight: 600, fontSize: headingSizes[block.level - 1] }}>
                    {renderInline(block.children)}
                </div>
            );
        case 'paragraph':
            return <p key={index} style={blockMargin}>{renderInline(block.children)}</p>;
        case 'list': {
            const items = block.items.map((item, i) => (
                // A single paragraph in an item is shown without its own margin, so lists stay compact.
                <li key={i} style={{ margin: '2px 0' }}>
                    {item.length === 1 && item[0].type === 'paragraph' ? renderInline(item[0].children) : renderBlocks(item)}
                </li>
            ));
            const listStyle: React.CSSProperties = { ...blockMargin, paddingLeft: 24 };
            return block.ordered
                ? <ol key={index} start={block.start} style={listStyle}>{items}</ol>
                : <ul key={index} style={{ ...listStyle, listStyleType: 'disc' }}>{items}</ul>;
        }
        case 'code':
            return (
                <pre key={index} style={{ ...blockMargin, ...codeStyle, display: 'block', padding: 8, whiteSpace: 'pre', overflowX: 'auto' }}>
                    {block.text}
                </pre>
            );
        case 'quote':
            return (
                <blockquote key={index} style={{ ...blockMargin, paddingLeft: 12, borderLeft: '3px solid rgba(128, 128, 128, 0.45)', opacity: 0.85 }}>
                    {renderBlocks(block.children)}
                </blockquote>
            );
        case 'rule':
            return <hr key={index} style={{ border: 0, borderTop: '1px solid rgba(128, 128, 128, 0.35)', margin: '8px 0' }} />;
    }
});

/** A release's notes from GitHub, formatted. They come from the plugin's repository, so nothing is inserted as HTML. */
export const ReleaseNotes: React.FC<{ markdown: string; }> = ({ markdown }) => {
    const blocks = useMemo(() => parseMarkdown(markdown), [markdown]);
    return (
        // Each block's bottom margin already spaces the last one from the box's edge.
        <div style={{ ...notesStyle, paddingBottom: 0 }}>{renderBlocks(blocks)}</div>
    );
};
