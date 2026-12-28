export interface Model {
  id: string;
  provider: string;
  name: string;
  contextLength?: number | null;
  acceptsImages?: boolean;
  /** US dollars for a million tokens; null when not said or not fixed. */
  promptPrice: number | null;
  completionPrice: number | null;
  reasoning: { levels: string[] };
  /** Whether the provider can be used now, which for most means its key is set. */
  available: boolean;
}

export interface Models {
  items: Model[];
  defaultModel: string;
}

/** A model as a person says it: without the provider, and without the vendor the provider puts before it. */
export const modelName = (id: string) => id.slice(id.indexOf(':') + 1).split('/').at(-1)!;

/** The models that can be used and hold every one of the words in their id or name. */
export function matching(models: Model[], words: string): Model[] {
  const wanted = words.toLowerCase().split(/\s+/).filter(Boolean);
  return models.filter(model => model.available && wanted.every(word => `${model.id} ${model.name}`.toLowerCase().includes(word)));
}

export const percent = (context: { tokens: number; window: number } | null | undefined) =>
  context && context.window > 0 ? Math.round((context.tokens / context.window) * 100) : null;

/** A count of tokens in the fewest figures that still say it. */
export const room = (tokens: number) => (tokens < 1_000_000 ? `${Math.round(tokens / 1000)}k` : `${Math.round(tokens / 100_000) / 10}M`);

export const price = (model: Model) =>
  model.promptPrice === null || model.completionPrice === null ? '' : `$${model.promptPrice} in, $${model.completionPrice} out`;
