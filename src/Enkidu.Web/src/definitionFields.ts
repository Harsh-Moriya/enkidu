import type { Definition } from './api';

/** A space's settings as the form holds them: text, where an empty one says nothing. */
export interface SpaceFields {
  name: string;
  description: string;
  instructions: string;
  lead: string;
  folder: string;
}

export const spaceForm = (before: Definition | null): SpaceFields => ({
  name: before?.name ?? '',
  description: before?.description ?? '',
  instructions: (before?.instructions ?? '').trim(),
  lead: before?.lead ?? '',
  folder: before?.workingFolder ?? '',
});

/** What to send so that the file says what the form says; only what differs, and null when nothing does. */
export function spaceChange(form: SpaceFields, before: Definition | null): Definition | null {
  const was = spaceForm(before);
  const asked: Definition = {};
  const unset: string[] = [];
  if (before === null) {
    asked.name = form.name.trim();
  }

  if (form.description.trim() !== was.description) {
    asked.description = form.description.trim();
  }

  if (form.instructions.trim() !== was.instructions) {
    asked.instructions = form.instructions.trim();
  }

  if (form.lead !== was.lead) {
    if (form.lead) {
      asked.lead = form.lead;
    } else {
      unset.push('lead');
    }
  }

  if (form.folder.trim() !== was.folder) {
    if (form.folder.trim()) {
      asked.workingFolder = form.folder.trim();
    } else {
      unset.push('working_folder');
    }
  }

  return changed(asked, unset);
}

const changed = (asked: Definition, unset: string[]): Definition | null => {
  const all = unset.length > 0 ? { ...asked, unset } : asked;
  return Object.keys(all).length > 0 ? all : null;
};
