import type { Call } from './steps';

const answered = 'The user answered: ';

/** What a finished question asked and was answered, or null for one that could not be put. The answer is null when none was given. */
export function askedOf(call: Call): { question: string; answer: string | null } | null {
  if (call.state === 'failed') {
    return null;
  }

  try {
    const { question } = JSON.parse(call.args) as { question: string };
    return { question, answer: call.result?.startsWith(answered) ? call.result.slice(answered.length) : null };
  } catch {
    return null;
  }
}

/** The words that answer a question: what was chosen, and what was written beside it. */
export const wordsFor = (chosen: string[], own: string) => [...chosen, own.trim()].filter(Boolean).join(', ');
