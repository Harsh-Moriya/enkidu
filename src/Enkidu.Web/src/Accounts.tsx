import { useEffect, useState } from 'react';
import {
  accounts,
  googleAccount,
  microsoftAccount,
  said,
  signOutOfServer,
  type Account,
  type AccountService,
  type GoogleAccount,
  type MicrosoftAccount,
  type SignInState,
} from './api';
import { Confirm } from './Confirm';
import { Icon, Lead } from './Icon';
import { PageBar } from './PageBar';
import { confirmed } from './passkey';
import { placeQuery } from './placeQuery';
import { go } from './route';
import { useMenu } from './useMenu';

const screenOf = (account: Account) => `/connection/${account.name}${placeQuery(account.space)}`;

const summary = (account: { state: SignInState; who: string | null; services: AccountService[] }, unconnected: string) =>
  account.state === 'none'
    ? unconnected
    : [account.who, account.services.filter(service => service.on).map(service => service.title).join(', ')].filter(Boolean).join(' · ');

function Own({ name, state, sub }: { name: string; state: SignInState; sub: string }) {
  return (
    <a className="row whole" href={`#/accounts/${name.toLowerCase()}`}>
      <Lead icon="mail" />
      <span>
        <span className="t">{name}</span>
        <span className="small">{sub}</span>
      </span>
      {state !== 'none' && <span className={state === 'ended' ? 'tag bad' : 'tag'}>{state === 'ended' ? 'sign in again' : 'connected'}</span>}
      <Icon name="next" />
    </a>
  );
}

/** The other services that are signed in to. */
export function Accounts({ wide }: { wide: boolean }) {
  const [list, setList] = useState<Account[] | null>(null);
  const [google, setGoogle] = useState<GoogleAccount | null>(null);
  const [microsoft, setMicrosoft] = useState<MicrosoftAccount | null>(null);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');
  // Counts what was signed out of here, after which the list is read again.
  const [signedOut, setSignedOut] = useState(0);
  const [signingOut, setSigningOut] = useState<Account | null>(null);
  useEffect(() => void accounts().then(setList, failure => setProblem(said(failure))), [signedOut]);
  useEffect(() => void googleAccount().then(setGoogle, failure => setProblem(said(failure))), []);
  useEffect(() => void microsoftAccount().then(setMicrosoft, failure => setProblem(said(failure))), []);
  const menu = useMenu<Account>('Account', account => [
    { label: 'Open', icon: 'next', press: () => go(screenOf(account)) },
    { label: 'Sign out', icon: 'cross', bad: true, press: () => setSigningOut(account) },
  ]);

  return (
    <>
      <PageBar title="Accounts" sub="mail, calendar and files" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {done && (
            <p className="note said" role="status">
              {done}
            </p>
          )}
          {google && microsoft && (
            <div className="list">
              <Own name="Google" state={google.state} sub={summary(google, 'Gmail, Drive and Calendar')} />
              <Own name="Microsoft" state={microsoft.state} sub={summary(microsoft, 'Outlook, its calendar and OneDrive')} />
            </div>
          )}
          {list && list.length > 0 && (
            <div className="list">
              {list.map(account => (
                <a key={`${account.space ?? ''}/${account.name}`} className="row holdable" href={`#${screenOf(account)}`} onContextMenu={menu.hold(account)}>
                  <Lead icon="plug" />
                  <span>
                    <span className="t">{account.name}</span>
                    <span className="small">{account.space ? `${account.address} · in ${account.space}` : account.address}</span>
                  </span>
                  <span className={account.state === 'ended' ? 'tag bad' : 'tag'}>{account.state === 'ended' ? 'sign in again' : 'connected'}</span>
                </a>
              ))}
            </div>
          )}
          {list?.length === 0 && (
            <p className="note">A server at an address that asks you to sign in has a button for it on its screen, under Skills and tools.</p>
          )}
          <p className="note">
            Agents use an account only when a request or a task needs it. Your passwords are never seen: you sign in on each service's own page.
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
          {menu.menu}
          {signingOut && (
            <Confirm
              label="Sign out"
              question={`Sign out of ${signingOut.name}? Agents can no longer use it.`}
              yes="Sign out"
              action={async () => {
                await confirmed(() => signOutOfServer(signingOut.name, signingOut.space));
                setDone('Signed out.');
                setSignedOut(count => count + 1);
              }}
              onClose={() => setSigningOut(null)}
            />
          )}
        </div>
      </div>
    </>
  );
}
