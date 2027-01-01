import { useState } from 'react';
import { change, exportUrl, said, type Conversation } from './api';
import { ChatMenu } from './ChatMenu';
import { goInstead } from './route';
import { useMenu } from './useMenu';

/** What a list of chats offers for one that is held. */
export function useChatMenu({
  open,
  onEdit,
  onUnarchived,
  onChanged,
}: {
  /** The chat whose screen is shown, which is left when that chat goes out of the list. */
  open: string | null;
  onEdit: (id: string, chat: Conversation | null) => void;
  onUnarchived: () => void;
  onChanged: () => void;
}) {
  // A chat whose new name is asked for, or whether it is to be deleted.
  const [asking, setAsking] = useState<{ chat: Conversation; first: 'rename' | 'delete' } | null>(null);
  const [problem, setProblem] = useState('');

  function gone(chat: Conversation) {
    onEdit(chat.id, null);
    onChanged();
    if (chat.id === open) {
      goInstead('/chats');
    }
  }

  async function shelve(chat: Conversation) {
    setProblem('');
    try {
      await change(chat.id, { archived: !chat.archivedAt });
      if (chat.archivedAt) {
        onEdit(chat.id, null);
        onUnarchived();
        onChanged();
      } else {
        gone(chat);
      }
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  const { hold, menu } = useMenu<Conversation>('Chat', chat => [
    { label: 'Rename', icon: 'pen', press: () => setAsking({ chat, first: 'rename' }) },
    { label: chat.archivedAt ? 'Unarchive' : 'Archive', icon: 'box', press: () => void shelve(chat) },
    { label: 'Export', icon: 'save', href: exportUrl(chat.id), download: `${chat.title ?? 'chat'}.md` },
    { label: 'Delete', icon: 'bin', bad: true, press: () => setAsking({ chat, first: 'delete' }) },
  ]);

  return {
    hold,
    problem: problem && (
      <p className="note problem" role="alert">
        {problem}
      </p>
    ),
    menu: (
      <>
        {menu}
        {asking && (
          <ChatMenu
            chat={asking.chat}
            first={asking.first}
            onClose={() => setAsking(null)}
            onChange={changed => {
              onEdit(changed.id, changed);
              onChanged();
            }}
            onGone={() => gone(asking.chat)}
          />
        )}
      </>
    ),
  };
}
