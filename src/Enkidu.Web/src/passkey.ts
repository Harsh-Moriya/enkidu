import { computer, post, Refusal, said } from './api';

interface Challenge<Options> {
  ceremony: string;
  options: Options;
}

/** Adds this device with the code from the server, which also signs it in. */
export async function pair(code: string, name: string): Promise<void> {
  const asked = (await post('/auth/pair', { code, name })) as Challenge<PublicKeyCredentialCreationOptionsJSON>;
  const made = await navigator.credentials.create({
    publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(asked.options),
  });
  await finish('/auth/pair/finish', asked.ceremony, made);
}

export const signIn = () => use('/auth/signin');

/** Adds this computer with a passphrase in place of a passkey, which also signs it in. */
export const pairWithPassphrase = (code: string, name: string, passphrase: string) =>
  post('/auth/pair/passphrase', { code, name, passphrase });

export const signInWithPassphrase = (passphrase: string) => post('/auth/passphrase', { passphrase });

export const confirmWithPassphrase = (passphrase: string) => post('/auth/confirm/passphrase', { passphrase });

/** The name of the computer this browser was added as with a passphrase; null when it was not. */
export const computerName = async () => (await computer()).name;

// What shows the box for a computer's passphrase; set by the part of the app that draws it.
let typed: (() => Promise<void>) | undefined;

export function askPassphraseWith(ask: () => Promise<void>) {
  typed = ask;
}

/** Shows that it is still the owner who holds the device, which the service asks for before what is risky. */
export async function confirm(): Promise<void> {
  try {
    await use('/auth/confirm');
  } catch (failure) {
    if (!(failure instanceof Refusal) || failure.code !== 'passphrase_needed' || !typed) {
      throw failure;
    }

    await typed();
  }
}

/** Makes a request, and where the service asks for the passkey first, uses it and makes the request once more. */
export async function confirmed<T>(request: () => Promise<T>): Promise<T> {
  try {
    return await request();
  } catch (failure) {
    if (!(failure instanceof Refusal) || failure.code !== 'passkey_needed') {
      throw failure;
    }

    await confirm();
    return request();
  }
}

async function use(path: string): Promise<void> {
  const asked = (await post(path)) as Challenge<PublicKeyCredentialRequestOptionsJSON>;
  const used = await navigator.credentials.get({
    publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(asked.options),
  });
  await finish(`${path}/finish`, asked.ceremony, used);
}

/** What to tell the user about a failure to pair or sign in, where the browser's errors are about the passkey. */
export function saidOfPasskey(failure: unknown): string {
  if (failure instanceof DOMException) {
    if (failure.name === 'NotAllowedError') {
      return 'The passkey prompt was closed or timed out. Try again.';
    }

    if (failure.name === 'InvalidStateError') {
      return 'This device is already added. Sign in instead.';
    }
  }

  return said(failure);
}

async function finish(path: string, ceremony: string, credential: Credential | null): Promise<void> {
  await post(path, { ceremony, credential: (credential as PublicKeyCredential).toJSON() });
}
