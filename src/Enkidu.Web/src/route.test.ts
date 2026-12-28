import { describe, expect, it } from 'vitest';
import { parseRoute } from './route';

describe('the address', () => {
  it.each([
    ['#/tasks', { view: 'tasks' }],
    ['#/tasks/new', { view: 'taskForm', id: null }],
    ['#/task/abc', { view: 'task', id: 'abc' }],
    ['#/task/abc/edit', { view: 'taskForm', id: 'abc' }],
    ['#/chat/abc', { view: 'chat', id: 'abc' }],
    ['#/task', { view: 'today' }],
  ])('%s', (hash, route) => expect(parseRoute(hash)).toEqual(route));
});
