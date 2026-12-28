import { useEffect, useState } from 'react';
import { said, usage, type Usage as Report } from './api';
import { cost } from './names';
import { PageBar } from './PageBar';
import { goInstead } from './route';
import { behind, daysAgo, groupName, shares } from './usageFields';

const groupings = ['day', 'agent', 'model', 'chat', 'purpose'];

// Chats can be many; the ones that took the most are listed.
const most = 50;

/** What the models were asked and what it cost. */
export function Usage({
  since,
  by,
  wide,
}: {
  /** 7 or 30 for that many days up to today, or the first day as yyyy-MM-dd. */
  since: string;
  by: string;
  wide: boolean;
}) {
  const [report, setReport] = useState<Report | null>(null);
  const [problem, setProblem] = useState('');
  const dated = since.includes('-');
  // Whether the box for a first day is shown, which it also is before a day is chosen.
  const [picking, setPicking] = useState(dated);
  useEffect(() => {
    let wanted = true;
    setProblem('');
    usage(by, dated ? since : since === '30' ? null : daysAgo(Number(since))).then(
      read => wanted && setReport(read),
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [since, by, dated]);
  const show = (since: string, by: string) => goInstead(`/usage?${new URLSearchParams({ since, by })}`);
  const chip = (label: string, pressed: boolean, press: () => void) => (
    <button key={label} type="button" aria-pressed={pressed} onClick={press}>
      {label}
    </button>
  );
  const part = report ? shares(report.groups) : [];
  const unpriced = report?.total.unpricedCalls ?? 0;

  return (
    <>
      <PageBar title="Usage" sub={report ? `${report.from} to ${report.to}` : undefined} backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <div className="chips" role="group" aria-label="Time">
            {['7', '30'].map(days =>
              chip(`${days} days`, !picking && since === days, () => {
                setPicking(false);
                show(days, by);
              }),
            )}
            {chip('Since…', picking, () => setPicking(true))}
          </div>
          {picking && (
            <input
              className="input"
              type="date"
              aria-label="First day"
              value={dated ? since : ''}
              onChange={event => event.target.value && show(event.target.value, by)}
            />
          )}
          <div className="chips" role="group" aria-label="Grouped by">
            {groupings.map(one => chip(one[0]!.toUpperCase() + one.slice(1), by === one, () => show(since, one)))}
          </div>
          <p className="problem" role="alert">
            {problem}
          </p>
          {report && (
            <>
              <div className="card">
                <p className="big">{cost(report.total.costUsd) || 'no price'}</p>
                <p className="small">{behind(report.total)}</p>
                {unpriced > 0 && report.total.costUsd !== null && <p className="small">{unpriced} of the calls report no price.</p>}
              </div>
              {report.groups.length > 0 && (
                <ul className="card spent" aria-label="Spent">
                  {report.groups.slice(0, most).map((group, at) => (
                    <li key={group.key}>
                      <span>{groupName(group, by)}</span>
                      <span>{cost(group.costUsd) || '·'}</span>
                      <i style={{ width: `${part[at]}%` }} />
                    </li>
                  ))}
                </ul>
              )}
              {report.groups.length > most && <p className="note">{report.groups.length - most} more took less.</p>}
              {report.groups.length === 0 && <p className="note">Nothing was asked of a model in this time.</p>}
            </>
          )}
        </div>
      </div>
    </>
  );
}
