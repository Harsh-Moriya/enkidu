import { describe, expect, it } from 'vitest';
import { matching, modelName, percent, price, room, type Model } from './models';

const model = (id: string, name: string, available = true): Model => ({
  id,
  provider: 'a',
  name,
  promptPrice: 0.14,
  completionPrice: 0.28,
  reasoning: { levels: [] },
  available,
});

describe('models', () => {
  it('names a model without its provider and vendor', () => {
    expect(modelName('openrouter:anthropic/claude-sonnet')).toBe('claude-sonnet');
    expect(modelName('ollama:llama3:8b')).toBe('llama3:8b');
  });

  it('lists the models that can be used and hold every word', () => {
    const all = [model('a:x/flash', 'DeepSeek Flash'), model('a:x/pro', 'DeepSeek Pro'), model('b:y/flash', 'Other Flash', false)];
    expect(matching(all, 'flash DEEP').map(one => one.id)).toEqual(['a:x/flash']);
    expect(matching(all, ' ').map(one => one.id)).toEqual(['a:x/flash', 'a:x/pro']);
  });

  it('says how full the context is', () => {
    expect(percent({ tokens: 84_000, window: 200_000 })).toBe(42);
    expect(percent(null)).toBeNull();
  });

  it('says a room in thousands or millions of tokens', () => {
    expect([200_000, 128_000, 1_048_576, 2_097_152].map(room)).toEqual(['200k', '128k', '1M', '2.1M']);
  });

  it('says what a model costs, where that is known', () => {
    expect(price(model('a:b', 'B'))).toBe('$0.14 in, $0.28 out');
    expect(price({ ...model('a:b', 'B'), promptPrice: null })).toBe('');
  });
});
