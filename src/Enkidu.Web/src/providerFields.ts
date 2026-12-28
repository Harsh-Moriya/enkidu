import type { Provider } from './api';

/** Where the key of a provider stands, in a few words. */
export const keyWords = (provider: Provider) =>
  !provider.keyName
    ? 'used without a key'
    : provider.keySource === 'environment'
      ? 'key from the server’s environment'
      : provider.keySource === 'file'
        ? 'key set'
        : 'no key';
