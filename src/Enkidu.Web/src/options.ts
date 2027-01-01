import type { NamedModel } from './api';
import { modelName, price, type Model } from './models';

/** One thing a selector offers. */
export interface Option {
  value: string;
  title: string;
  small?: string;
  /** More that a search finds it by. */
  words?: string;
}

/** Those that hold every one of the words, in what they show or in what they stand for. */
export function narrowed(options: Option[], words: string): Option[] {
  const wanted = words.toLowerCase().split(/\s+/).filter(Boolean);
  return options.filter(one => {
    const held = `${one.title} ${one.small ?? ''} ${one.value} ${one.words ?? ''}`.toLowerCase();
    return wanted.every(word => held.includes(word));
  });
}

/** The models that can be used, and the one chosen even where it cannot be, so that it still shows. */
export function modelOptions(models: Model[], chosen?: string | null): Option[] {
  const usable = models
    .filter(model => model.available)
    .map(model => ({
      value: model.id,
      title: modelName(model.id),
      small: [model.provider, price(model)].filter(Boolean).join(' · '),
      words: model.name,
    }));
  return chosen && !usable.some(one => one.value === chosen)
    ? [{ value: chosen, title: modelName(chosen), small: chosen.slice(0, chosen.indexOf(':')), words: '' }, ...usable]
    : usable;
}

/** A model that does one job, such as making pictures, with what it costs. */
export const priced = (model: NamedModel): Option => ({ value: model.id, title: model.name, small: model.price ?? 'price not given' });

// Zones a browser may still list by an earlier name, which a search for the present one would miss.
const renamed: Record<string, string> = {
  'Asia/Calcutta': 'Asia/Kolkata',
  'Asia/Katmandu': 'Asia/Kathmandu',
  'Asia/Rangoon': 'Asia/Yangon',
  'Asia/Saigon': 'Asia/Ho_Chi_Minh',
  'Europe/Kiev': 'Europe/Kyiv',
};

/** A zone by the name it has now. */
export const presentZone = (zone: string) => renamed[zone] ?? zone;

/** The time zones to choose from. One chosen under an earlier name keeps it, and is shown as it is written now. */
export function zoneOptions(zones: string[], chosen = ''): Option[] {
  const all = new Map([...zones, 'UTC'].map(zone => [presentZone(zone), presentZone(zone)]));
  if (chosen) {
    all.set(presentZone(chosen), chosen);
  }

  return [...all].map(([shown, value]) => ({ value, title: shown.replaceAll('_', ' ') }));
}
