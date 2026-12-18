/**
 * Copyright © Veeam Software Group GmbH.
 */

/*
 * A small Markdown parser for GitHub release notes. It returns a tree that ReleaseNotes renders as React elements,
 * so text from a plugin's repository is never inserted as HTML. It covers what release notes use: headings, lists
 * (nested), paragraphs with GitHub's line breaks, fenced code, block quotes, rules, bold, italics, strikethrough,
 * inline code and links (only http and https). HTML in the notes is shown as text; HTML comments are dropped.
 */

export type MarkdownInline =
    | { type: 'text'; text: string; }
    | { type: 'break'; }
    | { type: 'code'; text: string; }
    | { type: 'strong' | 'em' | 'strike'; children: MarkdownInline[]; }
    | { type: 'link'; href: string; children: MarkdownInline[]; };

export type MarkdownBlock =
    | { type: 'heading'; level: number; children: MarkdownInline[]; }
    | { type: 'paragraph'; children: MarkdownInline[]; }
    | { type: 'list'; ordered: boolean; start: number; items: MarkdownBlock[][]; }
    | { type: 'code'; text: string; }
    | { type: 'quote'; children: MarkdownBlock[]; }
    | { type: 'rule'; };

const FENCE = /^ {0,3}(`{3,}|~{3,})/;
const HEADING = /^ {0,3}(#{1,6})(?:\s+(.*?))?\s*#*\s*$/;
const RULE = /^ {0,3}([-*_])(?:\s*\1){2,}\s*$/;
const QUOTE = /^ {0,3}>\s?/;
const LIST_ITEM = /^(\s*)([-*+]|\d{1,9}[.)])(\s+|$)(.*)$/;

const indentOf = (line: string): number => line.length - line.trimStart().length;

const isBlank = (line: string): boolean => line.trim().length === 0;

/** True for a line that starts a block other than a paragraph (it ends a paragraph or a lazy list continuation). */
const startsBlock = (line: string): boolean =>
    FENCE.test(line) || HEADING.test(line) || RULE.test(line) || QUOTE.test(line) || LIST_ITEM.test(line);

/** Only web links are followed; anything else (javascript:, data:, relative paths) is shown as text. */
export const safeHref = (url: string): string | null => {
    try {
        const parsed = new URL(url.trim());
        return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.href : null;
    } catch {
        return null;
    }
};

const dedent = (lines: string[], amount: number): string[] =>
    lines.map(line => line.slice(Math.min(amount, indentOf(line))));

const parseBlocks = (lines: string[]): MarkdownBlock[] => {
    const blocks: MarkdownBlock[] = [];
    let i = 0;
    while (i < lines.length) {
        const line = lines[i];
        if (isBlank(line)) {
            i++;
            continue;
        }

        const fence = FENCE.exec(line);
        if (fence) {
            const marker = fence[1];
            const indent = indentOf(line);
            const code: string[] = [];
            i++;
            while (i < lines.length && !lines[i].trimStart().startsWith(marker)) {
                code.push(dedent([lines[i]], indent)[0]);
                i++;
            }
            i++; // Closing fence (or end of text).
            blocks.push({ type: 'code', text: code.join('\n') });
            continue;
        }

        const heading = HEADING.exec(line);
        if (heading) {
            blocks.push({ type: 'heading', level: heading[1].length, children: parseInline(heading[2] ?? '') });
            i++;
            continue;
        }

        if (RULE.test(line)) {
            blocks.push({ type: 'rule' });
            i++;
            continue;
        }

        if (QUOTE.test(line)) {
            const quoted: string[] = [];
            while (i < lines.length && !isBlank(lines[i]) && (QUOTE.test(lines[i]) || !startsBlock(lines[i]))) {
                quoted.push(lines[i].replace(QUOTE, ''));
                i++;
            }
            blocks.push({ type: 'quote', children: parseBlocks(quoted) });
            continue;
        }

        const first = LIST_ITEM.exec(line);
        if (first) {
            const ordered = /\d/.test(first[2]);
            const listIndent = first[1].length;
            const items: MarkdownBlock[][] = [];
            while (i < lines.length) {
                const item = LIST_ITEM.exec(lines[i]);
                if (!item || item[1].length !== listIndent || /\d/.test(item[2]) !== ordered) {
                    break;
                }
                // Lines indented past the marker belong to the item, as do "lazy" lines that just continue its text.
                const contentIndent = item[1].length + item[2].length + Math.max(1, Math.min(item[3].length, 4));
                const content = [item[4]];
                i++;
                while (i < lines.length) {
                    const next = lines[i];
                    if (isBlank(next)) {
                        const following = lines.slice(i + 1).find(l => !isBlank(l));
                        if (following !== undefined && indentOf(following) >= contentIndent) {
                            content.push('');
                            i++;
                            continue;
                        }
                        break;
                    }
                    if (indentOf(next) >= contentIndent) {
                        content.push(next.slice(contentIndent));
                    } else if (indentOf(next) > listIndent && LIST_ITEM.test(next)) {
                        // A nested list indented less than the item's text, as many editors write it.
                        content.push(next.slice(indentOf(next)));
                    } else if (!startsBlock(next) && content[content.length - 1] !== '') {
                        content.push(next.trimStart());
                    } else {
                        break;
                    }
                    i++;
                }
                items.push(parseBlocks(content));
                // A blank line between items keeps the list going.
                if (i < lines.length && isBlank(lines[i])) {
                    const next = lines.slice(i).findIndex(l => !isBlank(l));
                    const candidate = next >= 0 ? LIST_ITEM.exec(lines[i + next]) : null;
                    if (candidate && candidate[1].length === listIndent && /\d/.test(candidate[2]) === ordered) {
                        i += next;
                    }
                }
            }
            blocks.push({ type: 'list', ordered, start: ordered ? parseInt(first[2], 10) : 1, items });
            continue;
        }

        const paragraph: string[] = [];
        while (i < lines.length && !isBlank(lines[i]) && (paragraph.length === 0 || !startsBlock(lines[i]))) {
            paragraph.push(lines[i].trim());
            i++;
        }
        blocks.push({ type: 'paragraph', children: parseInline(paragraph.join('\n')) });
    }
    return blocks;
};

const TRAILING_URL_PUNCTUATION = /[.,;:!?)\]'"]+$/;

/** Finds the closing delimiter of an emphasis run that starts at `from`, or -1. */
const findClosing = (text: string, delimiter: string, from: number): number => {
    let at = text.indexOf(delimiter, from);
    while (at >= 0) {
        // The text inside can't start or end with a space ("* not emphasis *").
        if (at > from && !/\s/.test(text[at - 1]) && !/\s/.test(text[from])) {
            return at;
        }
        at = text.indexOf(delimiter, at + 1);
    }
    return -1;
};

export const parseInline = (text: string): MarkdownInline[] => {
    const nodes: MarkdownInline[] = [];
    let plain = '';
    const flush = () => {
        if (plain) {
            nodes.push({ type: 'text', text: plain });
            plain = '';
        }
    };

    let i = 0;
    while (i < text.length) {
        const rest = text.slice(i);
        const ch = text[i];

        if (ch === '\\' && i + 1 < text.length && /[\\`*_{}[\]()#+\-.!~<>|]/.test(text[i + 1])) {
            plain += text[i + 1];
            i += 2;
            continue;
        }

        if (ch === '\n') {
            flush();
            nodes.push({ type: 'break' });
            i++;
            continue;
        }

        if (ch === '`') {
            const ticks = /^`+/.exec(rest)![0];
            const end = text.indexOf(ticks, i + ticks.length);
            if (end > 0) {
                flush();
                nodes.push({ type: 'code', text: text.slice(i + ticks.length, end).trim() });
                i = end + ticks.length;
                continue;
            }
        }

        // [text](url "title") and ![alt](url): an image becomes a link to it, so nothing is loaded from the web.
        const link = /^!?\[((?:[^\][]|\[[^\][]*\])*)\]\(\s*<?((?:[^\s()<>]|\([^\s()]*\))+)>?(?:\s+["'(][^)]*["')])?\s*\)/.exec(rest);
        if (link) {
            const href = safeHref(link[2]);
            const label = link[1] || link[2];
            flush();
            nodes.push(href
                ? { type: 'link', href, children: parseInline(label) }
                : { type: 'text', text: label });
            i += link[0].length;
            continue;
        }

        const autolink = /^<(https?:\/\/[^\s>]+)>/.exec(rest);
        if (autolink) {
            const href = safeHref(autolink[1]);
            if (href) {
                flush();
                nodes.push({ type: 'link', href, children: [{ type: 'text', text: autolink[1] }] });
                i += autolink[0].length;
                continue;
            }
        }

        const bare = /^https?:\/\/[^\s<]+/.exec(rest);
        if (bare && (i === 0 || /[\s(]/.test(text[i - 1]))) {
            const url = bare[0].replace(TRAILING_URL_PUNCTUATION, '');
            const href = safeHref(url);
            if (href) {
                flush();
                nodes.push({ type: 'link', href, children: [{ type: 'text', text: url }] });
                i += url.length;
                continue;
            }
        }

        const emphasis = [
            { delimiter: '**', type: 'strong' as const },
            { delimiter: '__', type: 'strong' as const },
            { delimiter: '~~', type: 'strike' as const },
            { delimiter: '*', type: 'em' as const },
            { delimiter: '_', type: 'em' as const },
        ].find(e => rest.startsWith(e.delimiter));
        // Underscores inside words (snake_case) aren't emphasis.
        if (emphasis && !(emphasis.delimiter[0] === '_' && i > 0 && /\w/.test(text[i - 1]))) {
            const start = i + emphasis.delimiter.length;
            const end = findClosing(text, emphasis.delimiter, start);
            const after = end + emphasis.delimiter.length;
            if (end > start && !(emphasis.delimiter[0] === '_' && after < text.length && /\w/.test(text[after]))) {
                flush();
                nodes.push({ type: emphasis.type, children: parseInline(text.slice(start, end)) });
                i = after;
                continue;
            }
            // An unclosed "**" is text; its second "*" mustn't open italics.
            plain += emphasis.delimiter;
            i += emphasis.delimiter.length;
            continue;
        }

        plain += ch;
        i++;
    }
    flush();
    return nodes;
};

export const parseMarkdown = (markdown: string): MarkdownBlock[] => {
    const withoutComments = markdown.replace(/\r\n?/g, '\n').replace(/<!--[\s\S]*?-->/g, '');
    return parseBlocks(withoutComments.replace(/\t/g, '    ').split('\n'));
};
