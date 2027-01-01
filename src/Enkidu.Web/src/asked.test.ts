import { expect, it } from 'vitest';
import { askedOf, wordsFor } from './asked';
import type { Call } from './steps';

const call = (state: Call['state'], result: string, args = '{"question":"How?"}'): Call => ({
  key: 'c',
  turnId: 't',
  kind: 'tool',
  id: 'c',
  name: 'ask_user',
  args,
  state,
  result,
});

it('reads what a question was answered, and that it was not', () => {
  expect(askedOf(call('done', 'The user answered: By train'))).toEqual({ question: 'How?', answer: 'By train' });
  expect(askedOf(call('done', 'The user chose not to answer.'))).toEqual({ question: 'How?', answer: null });
});

it('has nothing to say of a question that could not be put', () => {
  expect(askedOf(call('failed', 'question is required'))).toBeNull();
  expect(askedOf(call('done', '', 'not json'))).toBeNull();
});

it('puts what was written after what was chosen', () => {
  expect(wordsFor(['City Palace', 'Boat'], ' and a good cafe ')).toBe('City Palace, Boat, and a good cafe');
  expect(wordsFor([], '  ')).toBe('');
});
