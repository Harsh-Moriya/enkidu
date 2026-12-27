import { post, Refusal } from './api';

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

export async function signIn(): Promise<void> {
  const asked = (await post('/auth/signin')) as Challenge<PublicKeyCredentialRequestOptionsJSON>;
  const used = await navigator.credentials.get({
    publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(asked.options),
  });
  await finish('/auth/signin/finish', asked.ceremony, used);
}

/** What to tell the user about a failure to pair or sign in. */
export function said(failure: unknown): string {
  if (failure instanceof Refusal) {
    return failure.message;
  }

  if (failure instanceof DOMException) {
    if (failure.name === 'NotAllowedError') {
      return 'The fingerprint prompt was closed or timed out. Try again.';
    }

    if (failure.name === 'InvalidStateError') {
      return 'This device is already added. Sign in instead.';
    }

    return failure.message;
  }

  return 'Enkidu cannot be reached. Check the connection and try again.';
}

async function finish(path: string, ceremony: string, credential: Credential | null): Promise<void> {
  await post(path, { ceremony, credential: (credential as PublicKeyCredential).toJSON() });
}
