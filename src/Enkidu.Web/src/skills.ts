export interface Skill {
  name: string;
  description: string;
}

// What the terminal says for "/name words" (ChatSession.SkillRequest), so that a chat reads the same from either.
const asking = (name: string) => `Use the skill ${name} now: call load_skill with that name first, then follow it.`;
const purpose = ' What it is for this time: ';
const asked = /^Use the skill ([A-Za-z0-9-]+) now: call load_skill with that name first, then follow it\.(?: What it is for this time: ([\s\S]*))?$/;

/** What of a skill's name is being written, while the box holds a slash and no more than one word; null otherwise. */
export const typing = (text: string) => /^\/([A-Za-z0-9-]*)$/.exec(text)?.[1] ?? null;

/** The message to send for what was written: a request for the skill it names, or else the words as they are. */
export function request(text: string, skills: Skill[]): string {
  const [, name, words = ''] = /^\/([A-Za-z0-9-]+)(?:[ \t]+(.*))?$/.exec(text) ?? [];
  if (!name || !skills.some(skill => skill.name === name)) {
    return text;
  }

  return words.trim() ? `${asking(name)}${purpose}${words.trim()}` : asking(name);
}

/** A message as its writer wrote it. */
export function shown(message: string): string {
  const [, name, words] = asked.exec(message) ?? [];
  return name ? [`/${name}`, words].filter(Boolean).join(' ') : message;
}
