import { describe, expect, it } from 'vitest';
import { narrowed, modelOptions, zoneOptions } from './options';
import type { Model } from './models';

const model = (id: string, name: string, available = true): Model => ({
  id,
  provider: id.split(':')[0]!,
  name,
  promptPrice: 0.14,
  completionPrice: 0.28,
  reasoning: { levels: [] },
  available,
});

describe('options', () => {
  const all = [model('a:x/flash', 'DeepSeek Flash'), model('a:x/pro', 'DeepSeek Pro'), model('b:y/flash', 'Other Flash', false)];

  it('offers the models that can be used, and finds them by every word', () => {
    const options = modelOptions(all);
    expect(options.map(one => [one.value, one.title, one.small])[0]).toEqual(['a:x/flash', 'flash', 'a · $0.14 in, $0.28 out']);
    expect(narrowed(options, 'flash DEEP').map(one => one.value)).toEqual(['a:x/flash']);
    expect(narrowed(options, ' ').map(one => one.value)).toEqual(['a:x/flash', 'a:x/pro']);
  });

  it('keeps showing a chosen model that cannot be used now', () => {
    expect(modelOptions(all, 'b:y/flash').map(one => one.value)).toEqual(['b:y/flash', 'a:x/flash', 'a:x/pro']);
    expect(modelOptions(all, 'a:x/pro').map(one => one.value)).toEqual(['a:x/flash', 'a:x/pro']);
  });

  it('writes time zones as they are named now', () => {
    const options = zoneOptions(['America/New_York', 'Asia/Calcutta']);
    expect(narrowed(options, 'kolkata').map(one => one.value)).toEqual(['Asia/Kolkata']);
    expect(narrowed(options, 'new york').map(one => one.value)).toEqual(['America/New_York']);
    expect(narrowed(options, 'utc').map(one => one.value)).toEqual(['UTC']);
  });

  it('keeps the name a time zone was chosen under, once', () => {
    expect(narrowed(zoneOptions(['Asia/Calcutta'], 'Asia/Calcutta'), 'asia')).toEqual([{ value: 'Asia/Calcutta', title: 'Asia/Kolkata' }]);
    expect(zoneOptions([], 'India Standard Time').map(one => one.value)).toEqual(['UTC', 'India Standard Time']);
  });
});
