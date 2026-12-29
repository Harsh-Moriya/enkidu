import { describe, expect, it } from 'vitest';
import huge from '../public/icon-1024.png?inline';
import small from '../public/icon-192.png?inline';
import large from '../public/icon-512.png?inline';
import manifest from '../public/manifest.webmanifest?raw';

const address = async (name: string, picture: string) => {
  const bytes = Uint8Array.from(atob(picture.slice(picture.indexOf(',') + 1)), one => one.charCodeAt(0));
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  return `/${name}?v=${[...digest.slice(0, 4)].map(byte => byte.toString(16).padStart(2, '0')).join('')}`;
};

describe('the installed app', () => {
  // A phone takes new icons only when the manifest names other addresses.
  it('names each icon by what is in it', async () => {
    const named = (JSON.parse(manifest) as { icons: { src: string }[] }).icons.map(icon => icon.src);
    const biggest = await address('icon-1024.png', huge);

    expect(named).toEqual([await address('icon-192.png', small), await address('icon-512.png', large), biggest, biggest]);
  });
});
