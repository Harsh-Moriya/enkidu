import type { DocumentChange } from './api';

/** A document's path as the service keeps it: without .md and stray slashes. */
export const documentPath = (typed: string) =>
  typed
    .trim()
    .replaceAll('\\', '/')
    .replace(/^\/+|\/+$/g, '')
    .replace(/\.md$/, '');

export interface DocumentFields {
  description: string;
  text: string;
}

/** What to send so that a document says what the form says; only what differs, and null when nothing does. */
export function documentChange(form: DocumentFields, before: DocumentFields | null): DocumentChange | null {
  const asked: DocumentChange = {};
  if (form.description.trim() !== before?.description.trim()) {
    asked.description = form.description.trim();
  }

  if (form.text.trim() !== before?.text.trim()) {
    asked.text = form.text.trim();
  }

  return Object.keys(asked).length > 0 ? asked : null;
}

/** A file's path inside the files folder it is in, which is what moving it takes. */
export const insideFiles = (path: string) => path.replace(/^(spaces\/[^/]+\/)?files\//, '');
