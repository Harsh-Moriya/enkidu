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

/** A list a file may leave out, which is not the same as one that names nothing. */
export interface Only {
  named: boolean;
  list: string;
}

export interface AgentFields {
  name: string;
  /** The space a new one belongs to; empty for one that works everywhere. */
  space: string;
  description: string;
  instructions: string;
  model: string;
  reasoning: string;
  tools: Only;
  agents: Only;
  spaces: Only;
}

const only = (list: string[] | null | undefined): Only => ({ named: list != null, list: (list ?? []).join(', ') });

const names = (field: Only) => field.list.split(/[\s,]+/).filter(Boolean);

export const agentForm = (before: Definition | null, space = ''): AgentFields => ({
  name: before?.name ?? '',
  space,
  description: before?.description ?? '',
  instructions: (before?.instructions ?? '').trim(),
  model: before?.model ?? '',
  reasoning: before?.reasoning ?? '',
  tools: only(before?.tools),
  agents: only(before?.delegatesTo),
  spaces: only(before?.delegatesToSpaces),
});

/** As {@link spaceChange}, for an agent. */
export function agentChange(form: AgentFields, before: Definition | null): Definition | null {
  const was = agentForm(before);
  const asked: Definition = {};
  const unset: string[] = [];
  if (before === null) {
    const name = form.name.trim();
    asked.name = form.space ? `${form.space}:${name}` : name;
  }

  if (form.description.trim() !== was.description) {
    asked.description = form.description.trim();
  }

  if (form.instructions.trim() !== was.instructions) {
    asked.instructions = form.instructions.trim();
  }

  for (const field of ['model', 'reasoning'] as const) {
    if (form[field].trim() !== was[field]) {
      if (form[field].trim()) {
        asked[field] = form[field].trim();
      } else {
        unset.push(field);
      }
    }
  }

  const lists = [
    ['tools', 'tools', 'tools'],
    ['agents', 'delegatesTo', 'delegates_to'],
    ['spaces', 'delegatesToSpaces', 'delegates_to_spaces'],
  ] as const;
  for (const [field, sent, filed] of lists) {
    if (!form[field].named) {
      if (was[field].named) {
        unset.push(filed);
      }
    } else if (!was[field].named || names(form[field]).join() !== names(was[field]).join()) {
      asked[sent] = names(form[field]);
    }
  }

  return changed(asked, unset);
}

const changed = (asked: Definition, unset: string[]): Definition | null => {
  const all = unset.length > 0 ? { ...asked, unset } : asked;
  return Object.keys(all).length > 0 ? all : null;
};
