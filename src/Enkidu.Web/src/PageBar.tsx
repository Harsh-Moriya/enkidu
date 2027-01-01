import type { ReactNode } from 'react';
import { Icon } from './Icon';
import { back } from './route';

/** The head of a screen that is come to from another, with the way back where that one is not beside it. */
export function PageBar({ title, sub, backTo, action }: { title: string; sub?: string; backTo?: string; action?: ReactNode }) {
  return (
    <header className="bar chat">
      {backTo && (
        <button type="button" className="icon back" aria-label="Back" onClick={() => back(backTo)}>
          <Icon name="back" />
        </button>
      )}
      <h1>
        <span className="title">{title}</span>
        {sub && <span className="sub">{sub}</span>}
      </h1>
      {action}
    </header>
  );
}
