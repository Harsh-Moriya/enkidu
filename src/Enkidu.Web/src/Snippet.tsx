import { isValidElement, useEffect, useState, type ReactNode } from 'react';
import { Icon } from './Icon';

/** A block of code in a reply, with what it is written in and a button that copies it. */
export function Snippet({ children }: { children: ReactNode }) {
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    if (copied) {
      const timer = setTimeout(() => setCopied(false), 2000);
      return () => clearTimeout(timer);
    }
  }, [copied]);
  const code = isValidElement<{ className?: string; children?: ReactNode }>(children) ? children.props : {};

  return (
    <div className="snippet">
      <header>
        {/language-(\S+)/.exec(code.className ?? '')?.[1] ?? 'text'}
        <button
          type="button"
          onClick={() => void navigator.clipboard.writeText(String(code.children ?? '').replace(/\n$/, '')).then(() => setCopied(true))}
        >
          <Icon name={copied ? 'check' : 'copy'} />
          {copied ? 'Copied' : 'Copy'}
        </button>
      </header>
      <pre>{children}</pre>
    </div>
  );
}
