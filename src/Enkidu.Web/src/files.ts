/** A file that was sent to the user, as a tool's result names it. */
export interface Sent {
  id: string;
  name: string;
  size: number;
}

export const largest = 20 * 1024 * 1024;

const sentLine = /^\[file: ([0-9a-f]{32}), (\d+) bytes, (.+)\]$/gm;

export const sentIn = (result: string): Sent[] =>
  [...result.matchAll(sentLine)].map(([, id, size, name]) => ({ id: id!, name: name!, size: Number(size) }));

const receivedLine = /^\[Received file: (.+) \(\d+ KB\)\]$/;
// What a message with files and no words of its own says, as one from Telegram does.
const noWords = 'No message came with it, so ask the user what to do with it.';

/** The message that goes with files kept in the chat's folder. */
export function compose(text: string, notes: string[]): string {
  if (notes.length === 0) {
    return text;
  }

  return text.trim() ? `${text}\n\n${notes.join('\n')}` : `${notes.join('\n')}\n${noWords}`;
}

/**
 * A sent message's own words, and the names of the files that went with it, without the pictures it shows itself: they are
 * the first of its picture files, as many as it has pictures.
 */
export function received(message: string, shown = 0): { text: string; files: string[] } {
  const files: string[] = [];
  const rest = message.split('\n').filter(line => {
    const path = receivedLine.exec(line)?.[1];
    if (path) {
      files.push(path.split('/').at(-1)!);
    }

    return !path;
  });
  if (files.length === 0) {
    return { text: message, files };
  }

  let hidden = shown;
  return {
    text: rest.filter(line => line !== noWords).join('\n').trim(),
    files: files.filter(name => !(typeOf(name)?.startsWith('image/') && hidden-- > 0)),
  };
}

export const sizeOf = (bytes: number) =>
  bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;

const kinds: Record<string, string> = {
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  gif: 'image/gif',
  webp: 'image/webp',
  pdf: 'application/pdf',
  txt: 'text/plain',
  csv: 'text/csv',
  mp3: 'audio/mpeg',
  mp4: 'video/mp4',
};

export type View = 'picture' | 'pdf' | 'markdown' | 'csv' | 'text';

const views: Record<string, View> = {
  png: 'picture',
  jpg: 'picture',
  jpeg: 'picture',
  gif: 'picture',
  webp: 'picture',
  svg: 'picture',
  pdf: 'pdf',
  md: 'markdown',
  csv: 'csv',
  txt: 'text',
  log: 'text',
  json: 'text',
  yaml: 'text',
  yml: 'text',
};

const endingOf = (name: string) => name.split('.').at(-1)!.toLowerCase();

/** How the app shows a file, by its name; undefined for one that is only saved. */
export const viewOf = (name: string): View | undefined => (name.includes('.') ? views[endingOf(name)] : undefined);

/** The icon that stands for a file's kind. */
export const iconOf = (name: string): 'image' | 'file' => (viewOf(name) === 'picture' ? 'image' : 'file');

/** The type a phone is told a file is, by its name; undefined for one it would not take to share. */
export const typeOf = (name: string): string | undefined => kinds[endingOf(name)];
