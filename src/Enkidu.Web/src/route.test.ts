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
    ['#/memory', { view: 'memory' }],
    ['#/permissions', { view: 'permissions', place: '' }],
    ['#/permissions?space=work&agent=clerk', { view: 'permissions', place: 'space=work&agent=clerk' }],
    ['#/memory/edit?target=user', { view: 'memoryFile', target: 'user', space: null, agent: null }],
    ['#/memory/edit?target=agent&space=work&agent=writer', { view: 'memoryFile', target: 'agent', space: 'work', agent: 'writer' }],
    ['#/memory/edit', { view: 'memory' }],
  ])('%s', (hash, route) => expect(parseRoute(hash)).toEqual(route));
});
