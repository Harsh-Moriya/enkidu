import { describe, expect, it } from 'vitest';
import type { UsageGroup } from './api';
import { behind, daysAgo, groupName, shares } from './usageFields';

const group = (more: Partial<UsageGroup>): UsageGroup => ({
  key: '',
  label: null,
  calls: 1,
  inputTokens: 0,
  outputTokens: 0,
  cachedTokens: 0,
  costUsd: null,
  unpricedCalls: 0,
  ...more,
});

describe('usage', () => {
  it('counts the days back from today, over a month end', () => {
    expect(daysAgo(7, new Date(2026, 2, 3, 23, 50))).toBe('2026-02-25');
  });

  it('says what is behind a sum', () => {
    expect(behind(group({ calls: 412, inputTokens: 2_100_000, cachedTokens: 1_281_000, outputTokens: 950 }))).toBe(
      '412 calls · 2.1M tokens in, 950 out · 61% cached',
    );
  });

  it('names a group, also one whose agent or chat is gone', () => {
    expect(groupName(group({ key: 'openrouter:vendor/thinker' }), 'model')).toBe('thinker');
    expect(groupName(group({ key: 'reply' }), 'purpose')).toBe('reply');
    expect(groupName(group({ key: '0199' }), 'chat')).toBe('a deleted chat');
    expect(groupName(group({ key: '' }), 'chat')).toBe('outside a chat');
    expect(groupName(group({ key: '0199', label: 'scout' }), 'agent')).toBe('scout');
  });

  it('shares by cost, and by tokens where no price is known', () => {
    expect(shares([group({ costUsd: 3, inputTokens: 1 }), group({ inputTokens: 9 })])).toEqual([100, 0]);
    expect(shares([group({ inputTokens: 1 }), group({ inputTokens: 2, outputTokens: 1 })])).toEqual([25, 75]);
    expect(shares([group({})])).toEqual([0]);
  });
});
