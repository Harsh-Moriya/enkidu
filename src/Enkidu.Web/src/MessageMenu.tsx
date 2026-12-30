import { useState, type MouseEvent } from 'react';
import { Icon } from './Icon';
import { Markdown } from './Markdown';
import { Menu } from './Menu';
import type { Point } from './place';
import { Sheet } from './Sheet';

export interface HeldMessage {
  at: Point;
  text: string;
  /** The part of it that was dragged over, if any was. */
  picked: string;
  reply: boolean;
}

/** A message that was held or right-clicked, or nothing where it has no words. */
export function heldMessage(event: MouseEvent<HTMLElement>, text: string, reply: boolean): HeldMessage | null {
  // React passes on what happens in an opened picture too, though it stands outside the message on the page.
  if (!text || !event.currentTarget.contains(event.target as Node)) {
    return null;
  }

  event.preventDefault();
  const marked = getSelection();
  const within = (node: Node | null) => event.currentTarget.contains(node);
  const picked = marked && !marked.isCollapsed && within(marked.anchorNode) && within(marked.focusNode) ? marked.toString() : '';
  return { at: { x: event.clientX, y: event.clientY }, text, picked, reply };
}

/** What can be done to a message. */
export function MessageMenu({ held, onClose }: { held: HeldMessage; onClose: () => void }) {
  const [picking, setPicking] = useState(false);
  const meant = held.picked || held.text;

  if (picking) {
    return (
      <Sheet label="Select text" onClose={onClose}>
        <div className={held.reply ? 'selectable prose' : 'selectable asis'}>
          {held.reply ? <Markdown text={held.text} /> : held.text}
        </div>
      </Sheet>
    );
  }

  return (
    <Menu label="Message" at={held.at} onClose={onClose}>
      <button
        type="button"
        onClick={() => {
          void navigator.clipboard.writeText(meant);
          onClose();
        }}
      >
        <Icon name="copy" />
        Copy
      </button>
      <button type="button" onClick={() => setPicking(true)}>
        <Icon name="text" />
        Select text
      </button>
      {'share' in navigator && (
        <button
          type="button"
          onClick={() => {
            // Closing the phone's list of apps is no failure.
            void navigator.share({ text: meant }).catch(() => {});
            onClose();
          }}
        >
          <Icon name="share" />
          Share
        </button>
      )}
    </Menu>
  );
}
