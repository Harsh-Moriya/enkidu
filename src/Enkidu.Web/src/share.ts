import { useState } from 'react';
import { typeOf } from './files';

/** Handing a file to another app on the phone, where the browser can do that with its kind. */
export function useShare(url: string, name: string) {
  const [problem, setProblem] = useState('');
  const type = typeOf(name);
  const shares = type !== undefined && !!navigator.canShare?.({ files: [new File([], name, { type })] });

  async function share() {
    setProblem('');
    try {
      const response = await fetch(url);
      if (!response.ok) {
        throw new Error();
      }

      await navigator.share({ files: [new File([await response.blob()], name, { type })] });
    } catch (failure) {
      // Closing the phone's list of apps is no failure.
      if ((failure as Error).name !== 'AbortError') {
        setProblem('It could not be shared. Save it instead.');
      }
    }
  }

  return { shares, share, problem };
}
