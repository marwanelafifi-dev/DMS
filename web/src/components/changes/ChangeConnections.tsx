import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { ChangePlanForm } from './ChangePlanForm';
import { changeApi, message, type Options, type Register, type Pcar } from './changeModel';

type Linked = { id: string; number: string; title: string };
export function PcarChangeRequests({
  pcar,
  editable,
  onReference,
}: {
  pcar: Pcar;
  editable: boolean;
  onReference: (reference: string) => void;
}) {
  const [links, setLinks] = useState<Linked[]>([]),
    [rows, setRows] = useState<Register>(),
    [options, setOptions] = useState<Options>(),
    [adding, setAdding] = useState(false);
  const [choice, setChoice] = useState(''),
    [page, setPage] = useState(1),
    [error, setError] = useState(''),
    [busy, setBusy] = useState(false);
  const reload = () => changeApi<Linked[]>('/for-pcar/' + pcar.taskId).then(setLinks);
  useEffect(() => {
    setChoice('');
    setAdding(false);
    setError('');
    reload().catch((e) => setError(message(e)));
  }, [pcar.taskId]);
  useEffect(() => {
    if (!editable) return;
    changeApi<Options>('/options')
      .then(setOptions)
      .catch((e) => setError(message(e)));
    changeApi<Register>('', 'GET', undefined, { page })
      .then(setRows)
      .catch((e) => setError(message(e)));
  }, [editable, page]);
  async function link() {
    const row = rows?.rows.find((r) => r.id === choice);
    if (!row) return;
    setBusy(true);
    try {
      await changeApi('/' + row.id + '/pcars', 'POST', { taskId: pcar.taskId, version: row.version });
      onReference(row.number);
      setChoice('');
      await reload();
    } catch (e) {
      setError(message(e));
    } finally {
      setBusy(false);
    }
  }
  if (!editable && !links.length && !error) return null;
  return (
    <section className="cr-panel">
      <h2>Linked change requests</h2>
      {links.map((c) => (
        <p key={c.id}>
          <Link to={'/changes/' + c.id}>
            {c.number} · {c.title}
          </Link>
          {editable && <button type="button" onClick={() => onReference(c.number)}>Use as response reference</button>}
        </p>
      ))}
      {editable && (
        <>
          <select
            aria-label="Existing change request"
            className="field-control"
            value={choice}
            onChange={(e) => setChoice(e.target.value)}
          >
            <option value="">Select existing CR</option>
            {rows?.rows
              .filter((c) => !links.some((l) => l.id === c.id))
              .map((c) => (
                <option key={c.id} value={c.id}>
                  {c.number} · {c.title}
                </option>
              ))}
          </select>
          {rows && rows.total > 50 && (
            <>
              <button onClick={() => setPage(page - 1)} disabled={page === 1}>
                Previous CRs
              </button>
              <button onClick={() => setPage(page + 1)} disabled={page * 50 >= rows.total}>
                More CRs
              </button>
            </>
          )}
          <button type="button" disabled={busy || !choice} onClick={link}>
            Link selected CR
          </button>{' '}
          {options?.canCreate && (
            <button type="button" onClick={() => setAdding(true)}>
              Create linked CR
            </button>
          )}
          {adding && options && (
            <ChangePlanForm
              options={options}
              pcar={pcar}
              onCancel={() => setAdding(false)}
              onSaved={(_, number) => {
                onReference(number);
                setAdding(false);
                reload().catch((e) => setError(message(e)));
              }}
            />
          )}
        </>
      )}
      {error && <p role="alert">{error}</p>}
    </section>
  );
}

export function MyChangeTile() {
  const [count, setCount] = useState<number | null>(null);
  useEffect(() => {
    changeApi<Register>('?mine=true')
      .then((r) => setCount(r.total))
      .catch(() => {});
  }, []);
  return count === null ? null : (
    <Link className="block rounded border bg-white p-4 dark:bg-navy-900" to="/changes?mine=true">
      My open CRs <strong>{count}</strong>
    </Link>
  );
}
export function ChangeDepartmentHeads() {
  const [options, setOptions] = useState<Options>(),
    [dep, setDep] = useState(''),
    [users, setUsers] = useState<string[]>([]),
    [feedback, setFeedback] = useState('');
  useEffect(() => {
    changeApi<Options>('/options')
      .then(setOptions)
      .catch(() => {});
  }, []);
  if (!options?.admin) return null;
  return (
    <section className="cr-panel">
      <h2>Change Request department heads</h2>
      <label>
        Department
        <select
          className="field-control"
          value={dep}
          onChange={(e) => {
            setDep(e.target.value);
            setUsers(options.heads.filter((h) => h.departmentId === e.target.value).map((h) => h.userId));
            setFeedback('');
          }}
        >
          <option value="">Select department</option>
          {options.departments.map((d) => (
            <option value={d.id} key={d.id}>
              {d.name}
            </option>
          ))}
        </select>
      </label>
      {dep && (
        <>
          <label>
            Authorized heads
            <select
              multiple
              className="field-control"
              value={users}
              onChange={(e) => setUsers(Array.from(e.target.selectedOptions, (o) => o.value))}
            >
              {options.users.map((u) => (
                <option key={u.id} value={u.id}>
                  {u.name}
                </option>
              ))}
            </select>
          </label>
          <button
            onClick={async () => {
              try {
                await changeApi('/departments/' + dep + '/heads', 'PUT', { users });
                setOptions(await changeApi<Options>('/options'));
                setFeedback('Heads saved');
              } catch (e) {
                setFeedback(message(e));
              }
            }}
          >
            Save heads
          </button>
        </>
      )}
      <p role="status">{feedback}</p>
    </section>
  );
}

type Deadline = { enabled: boolean; firstDays: number; secondDays: number; onDate: boolean };
type Policy = { implementation: Deadline; effectiveness: Deadline; repeatDays: number };
export function ChangePolicy() {
  const [policy, setPolicy] = useState<Policy>(),
    [feedback, setFeedback] = useState('');
  useEffect(() => {
    changeApi<Policy>('/policy')
      .then(setPolicy)
      .catch((e) => setFeedback(message(e)));
  }, []);
  if (!policy) return feedback ? <p role="alert">{feedback}</p> : null;
  return (
    <form
      className="cr-panel"
      onSubmit={async (e) => {
        e.preventDefault();
        try {
          await changeApi('/policy', 'PUT', policy);
          setFeedback('Change Request reminder policy saved');
        } catch (err) {
          setFeedback(message(err));
        }
      }}
    >
      <h2>Change Request reminder policy</h2>
      {(['implementation', 'effectiveness'] as const).map((key) => (
        <fieldset key={key}>
          <legend>{key === 'implementation' ? 'Implementation target' : 'Effectiveness review'}</legend>
          <label>
            <input
              type="checkbox"
              checked={policy[key].enabled}
              onChange={(e) => setPolicy({ ...policy, [key]: { ...policy[key], enabled: e.target.checked } })}
            />{' '}
            Enabled
          </label>
          {(['firstDays', 'secondDays'] as const).map((field, i) => (
            <label className="block" key={field}>
              {i ? 'Second' : 'First'} reminder, days before due{' '}
              <input
                type="number"
                min="1"
                max="365"
                required
                value={policy[key][field]}
                onChange={(e) =>
                  setPolicy({ ...policy, [key]: { ...policy[key], [field]: Number(e.target.value) } })
                }
              />
            </label>
          ))}
          <label>
            <input
              type="checkbox"
              checked={policy[key].onDate}
              onChange={(e) => setPolicy({ ...policy, [key]: { ...policy[key], onDate: e.target.checked } })}
            />{' '}
            Notify owner on due date
          </label>
        </fieldset>
      ))}
      <label>
        Repeat overdue escalation to owner and Quality every{' '}
        <input
          type="number"
          required
          min="1"
          max="365"
          value={policy.repeatDays}
          onChange={(e) => setPolicy({ ...policy, repeatDays: Number(e.target.value) })}
        />{' '}
        days
      </label>
      <button>Save CR reminder policy</button>
      <p role="status">{feedback}</p>
    </form>
  );
}
