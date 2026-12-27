/** What the service said was wrong, written for the user. */
export class Refusal extends Error {}

export interface Status {
  version: string;
}

/** The status of the service, or null when this browser is not signed in. */
export async function status(): Promise<Status | null> {
  const response = await fetch('/v1/status');
  if (response.status === 401) {
    return null;
  }

  return (await read(response)) as Status;
}

export async function post(path: string, body?: unknown): Promise<unknown> {
  return read(
    await fetch(path, {
      method: 'POST',
      headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    }),
  );
}

async function read(response: Response): Promise<unknown> {
  if (response.ok) {
    return response.status === 204 ? undefined : response.json();
  }

  if (response.status === 429) {
    throw new Refusal('Too many attempts. Wait a minute and try again.');
  }

  const problem = (await response.json().catch(() => null)) as { detail?: string } | null;
  throw new Refusal(problem?.detail ?? `Enkidu answered ${response.status}.`);
}
