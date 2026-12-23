import { Fragment, type ReactNode } from 'react';

/**
 * Shows what the AI wrote. Only a few marks are understood, and everything becomes plain text on the page: no links, no pictures, no HTML.
 * doubt: numbers and dates that the PC did not find in what was read. They are underlined where they stand.
 */
export function Words({ text, doubt = [] }: { text: string; doubt?: string[] | undefined }) {
  const words = doubt.map((d) => d.replace(/ \(it is a \w+\)$/, '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).filter(Boolean);
  const odd = words.length > 0 ? new RegExp(`(?<![\\d.,])(${words.join('|')})(?!\\d)`, 'g') : null;
  const flag: Flag = (t) => (odd ? t.split(odd).map((x, i) => (i % 2 === 1 ? <mark key={i}>{x}</mark> : x)) : t);
  return <>{text.split(/^```.*$/m).map((part, i) => (i % 2 === 1 ? <pre key={i} tabIndex={0}>{part.replace(/^\n|\n$/g, '')}</pre> : <Fragment key={i}>{blocks(part, flag)}</Fragment>))}</>;
}

type Flag = (text: string) => ReactNode;

function blocks(text: string, flag: Flag): ReactNode[] {
  const out: ReactNode[] = [];
  let list: { numbered: boolean; items: string[] } | null = null;
  const close = () => {
    if (!list) return;
    const items = list.items.map((t, i) => <li key={i}>{marks(t, flag)}</li>);
    out.push(list.numbered ? <ol key={out.length}>{items}</ol> : <ul key={out.length}>{items}</ul>);
    list = null;
  };
  for (const line of text.split('\n')) {
    const bullet = /^\s*[-*•]\s+(.*)$/.exec(line), number = /^\s*\d+[.)]\s+(.*)$/.exec(line), head = /^#{1,4}\s+(.*)$/.exec(line);
    const item = bullet ?? number;
    if (item) {
      const numbered = !bullet;
      if (!list || list.numbered !== numbered) { close(); list = { numbered, items: [] }; }
      list.items.push(item[1]!);
      continue;
    }
    close();
    if (head) out.push(<p key={out.length}><b>{marks(head[1]!, flag)}</b></p>);
    else if (line.trim()) out.push(<p key={out.length}>{marks(line, flag)}</p>);
  }
  close();
  return out;
}

function marks(text: string, flag: Flag): ReactNode[] {
  return text.split(/(\*\*[^*]+\*\*|`[^`]+`)/).map((t, i) => (t.startsWith('**') && t.length > 4 ? <b key={i}>{flag(t.slice(2, -2))}</b> : t.startsWith('`') && t.length > 2 ? <code key={i}>{t.slice(1, -1)}</code> : <Fragment key={i}>{flag(t)}</Fragment>));
}
