import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { apiClient } from '../../utils/api';
import { ChangePlanForm } from './ChangePlanForm';
import {
  changeApi,
  label,
  message,
  named,
  planningFields,
  saveFile,
  stageLabel,
  type Detail,
  type Options,
  type Pcar,
} from './changeModel';

const actionNames: Record<string, string> = {
  submit: 'Submit to Quality',
  route: 'Request approval',
  return: 'Return with notes',
  review: 'Confirm department review',
  approve: 'Approve',
  reject: 'Reject',
  implement: 'Mark implemented',
  evaluate: 'Record effectiveness evaluation',
  close: 'Confirm effective and close',
  further_action: 'Require further action',
  cancel: 'Cancel change request',
  delete: 'Permanently delete draft',
};

export function ChangeDetail({ id, options }: { id: string; options: Options }) {
  const navigate = useNavigate();
  const [detail, setDetail] = useState<Detail>(),
    [error, setError] = useState(''),
    [busy, setBusy] = useState(false),
    [editing, setEditing] = useState(false);
  const [action, setAction] = useState(''),
    [notes, setNotes] = useState(''),
    [classification, setClassification] = useState(''),
    [reviewers, setReviewers] = useState<Record<string, string>>({});
  const [follow, setFollow] = useState(''),
    [pcar, setPcar] = useState(''),
    [newFollow, setNewFollow] = useState(false),
    [choices, setChoices] = useState<Pcar[]>([]),
    [query, setQuery] = useState('');
  const load = useCallback(async () => {
    const d = await changeApi<Detail>('/' + id);
    setDetail(d);
    setClassification(d.cr.classification);
  }, [id]);
  useEffect(() => {
    load().catch((e) => setError(message(e)));
  }, [load]);
  useEffect(() => {
    if (action === 'further_action') {
      apiClient
        .getTasks({ register: 'pcar', search: query, pageSize: 50 })
        .then((r) => setChoices(r.data ?? []))
        .catch(() => {});
    }
  }, [action, query]);
  async function execute(fn: () => Promise<void>) {
    setError('');
    setBusy(true);
    try {
      await fn();
    } catch (e) {
      setError(message(e));
    } finally {
      setBusy(false);
    }
  }
  if (!detail) return <p role="status">{error || 'Loading change request…'}</p>;
  const { cr, actions } = detail;
  if (editing)
    return (
      <ChangePlanForm
        options={options}
        existing={cr}
        onCancel={() => setEditing(false)}
        onSaved={() => {
          setEditing(false);
          void execute(load);
        }}
      />
    );
  if (newFollow)
    return (
      <ChangePlanForm
        options={options}
        onCancel={() => setNewFollow(false)}
        onSaved={(newId) => {
          setFollow(newId);
          setPcar('');
          setNewFollow(false);
        }}
      />
    );
  const decide = () =>
    execute(async () => {
      await changeApi('/' + id + '/actions/' + action, 'POST', {
        version: cr.version,
        notes,
        classification,
        reviewers,
        followUpId: follow || null,
        followUpPcarId: pcar || null,
      });
      if (action === 'delete') {
        navigate('/changes');
        return;
      }
      setAction('');
      setNotes('');
      await load();
    });
  const upload = (file: File) =>
    execute(async () => {
      const data = new FormData();
      data.append('file', file);
      data.append('version', String(cr.version));
      await changeApi('/' + id + '/attachments', 'POST', data);
      await load();
    });
  const remove = (fileId: string) =>
    execute(async () => {
      await changeApi('/' + id + '/attachments/' + fileId, 'DELETE', undefined, { version: cr.version });
      await load();
    });
  const departments = cr.affectedDepartmentIds.length ? cr.affectedDepartmentIds : [cr.departmentId];
  const canUpload =
    cr.status === 'approved'
      ? actions.includes('implement')
      : actions.includes('edit') && ['draft', 'returned'].includes(cr.status);
  return (
    <main className="space-y-5">
      <Link to="/changes">Change Requests</Link>
      <header>
        <p>
          {cr.number} · Revision {cr.revision}
        </p>
        <h1 className="page-heading">{cr.title}</h1>
        <p>
          {label(cr.status)} {cr.stage && '· ' + stageLabel[cr.stage]}
        </p>
      </header>
      {error && <p role="alert">{error}</p>}
      <section className="cr-panel">
        <h2>Change plan</h2>
        <dl className="grid gap-4 md:grid-cols-3">
          {Object.entries({
            Department: named(options.departments, cr.departmentId),
            Requester: named(options.users, cr.requesterId),
            Owner: named(options.users, cr.ownerId),
            Category: label(cr.category),
            Source: label(cr.source),
            Classification: label(cr.classification),
            'Affected departments':
              cr.affectedDepartmentIds.map((d) => named(options.departments, d)).join(', ') ||
              (cr.noOtherDepartments ? 'None' : ''),
            'Product or design change': cr.productDesign ? 'Yes' : 'No',
            'External reference': cr.externalReference,
            'Implementation target': cr.targetDate,
            'Effectiveness review': cr.reviewDate,
            ...Object.fromEntries(
              Object.entries(planningFields).map(([key, name]) => [
                name,
                cr[key as keyof typeof planningFields],
              ]),
            ),
          }).map(([k, v]) => (
            <div key={k}>
              <dt>{k}</dt>
              <dd>{v || '—'}</dd>
            </div>
          ))}
        </dl>
        {cr.documentId && <Link to={'/documents?preview=' + cr.documentId}>Linked document</Link>}
        {cr.auditRecordId && <p>Audit / management review record: {cr.auditRecordId}</p>}
        {detail.pcars.map((p) => (
          <p key={p.taskId}>
            <Link to={'/pcars?highlight=' + p.taskId}>
              {p.findingNumber} {p.title}
            </Link>
          </p>
        ))}
        {cr.followUpId && <Link to={'/changes/' + cr.followUpId}>Follow-up change request</Link>}
        {cr.evaluation && (
          <p>
            <strong>Owner effectiveness evaluation</strong>
            <br />
            {cr.evaluation}
          </p>
        )}
        {actions.includes('edit') && <button onClick={() => setEditing(true)}>Edit plan</button>}
      </section>
      <section className="cr-panel">
        <h2>Evidence and attachments</h2>
        {detail.attachments.map((f) => (
          <div key={f.id}>
            <button
              onClick={() =>
                execute(async () =>
                  saveFile(
                    await changeApi<Blob>(
                      '/' + id + '/attachments/' + f.id,
                      'GET',
                      undefined,
                      undefined,
                      true,
                    ),
                    f.fileName,
                  ),
                )
              }
            >
              {f.fileName}
            </button>{' '}
            · {f.implementation ? 'Implementation' : 'Planning'} · Rev {f.revision}
            {canUpload && f.revision === cr.revision && f.implementation === (cr.status === 'approved') && (
              <button disabled={busy} onClick={() => remove(f.id)}>
                Remove
              </button>
            )}
          </div>
        ))}
        {canUpload && (
          <label>
            {cr.status === 'approved' ? 'Attach implementation evidence' : 'Attach planning file'}
            <input
              type="file"
              disabled={busy}
              onChange={(e) => {
                const file = e.target.files?.[0];
                if (file) void upload(file);
                e.target.value = '';
              }}
            />
          </label>
        )}
      </section>
      {detail.reviews.length > 0 && (
        <section className="cr-panel">
          <h2>Department reviews</h2>
          {detail.reviews.map((r) => (
            <p key={r.id}>
              Rev {r.revision} · {named(options.departments, r.departmentId)} ·{' '}
              {named(options.users, r.reviewerId)} · {r.decidedAt ? 'Reviewed' : 'Pending'}
            </p>
          ))}
        </section>
      )}
      <div className="flex flex-wrap gap-2">
        {actions
          .filter((a) => a !== 'edit')
          .map((a) => (
            <button
              key={a}
              disabled={busy}
              onClick={() => {
                setAction(a);
                setNotes('');
                setError('');
              }}
            >
              {actionNames[a]}
            </button>
          ))}
      </div>
      {action && (
        <form
          className="cr-panel"
          onSubmit={(e) => {
            e.preventDefault();
            void decide();
          }}
        >
          <h2>{actionNames[action]}</h2>
          {action === 'route' && (
            <>
              <label>
                Quality classification
                <select
                  className="field-control"
                  value={classification}
                  onChange={(e) => setClassification(e.target.value)}
                >
                  <option value="minor">Minor</option>
                  <option value="major">Major</option>
                </select>
              </label>
              {classification === 'major' &&
                departments.map((dep) => (
                  <label key={dep}>
                    {named(options.departments, dep)} reviewer
                    <select
                      required
                      className="field-control"
                      value={reviewers[dep] ?? ''}
                      onChange={(e) => setReviewers({ ...reviewers, [dep]: e.target.value })}
                    >
                      <option value="">Select independent head</option>
                      {options.heads
                        .filter((h) => h.departmentId === dep && h.userId !== cr.requesterId)
                        .map((h) => (
                          <option value={h.userId} key={h.userId}>
                            {named(options.users, h.userId)}
                          </option>
                        ))}
                    </select>
                  </label>
                ))}
            </>
          )}
          {action === 'further_action' && (
            <div>
              {follow ? (
                <p>
                  New follow-up CR selected{' '}
                  <button type="button" onClick={() => setFollow('')}>
                    Clear
                  </button>
                </p>
              ) : (
                <>
                  <button type="button" onClick={() => setNewFollow(true)}>
                    Create follow-up CR
                  </button>
                  <label>
                    Search P-CARs
                    <input
                      className="field-control"
                      value={query}
                      onChange={(e) => setQuery(e.target.value)}
                    />
                  </label>
                  <select aria-label="Follow-up P-CAR" value={pcar} onChange={(e) => setPcar(e.target.value)}>
                    <option value="">Select finding</option>
                    {choices.map((p) => (
                      <option key={p.taskId} value={p.taskId}>
                        {p.findingNumber} {p.title}
                      </option>
                    ))}
                  </select>
                </>
              )}
            </div>
          )}
          <label>
            {action === 'evaluate' ? 'Results against the approved effectiveness criteria' : 'Decision notes'}
            <textarea
              className="field-control"
              value={notes}
              required={[
                'return',
                'approve',
                'reject',
                'evaluate',
                'close',
                'further_action',
                'cancel',
                'delete',
              ].includes(action)}
              onChange={(e) => setNotes(e.target.value)}
            />
          </label>
          <button className="cr-primary" disabled={busy}>
            Confirm
          </button>{' '}
          <button type="button" onClick={() => setAction('')}>
            Back
          </button>
        </form>
      )}
      <section className="cr-panel">
        <h2>History</h2>
        {detail.history.map((e, i) => (
          <details key={i}>
            <summary>
              {label(e.action.replace(/^CR_/, '').toLowerCase())} · {named(options.users, e.userId)} ·{' '}
              {new Date(e.createdAt).toLocaleString()}
            </summary>
            <p>{e.metadata.Notes}</p>
            {Object.entries(e.metadata.Changes ?? {}).map(([f, v]) => (
              <p key={f}>
                {f}: {JSON.stringify(v.from)} → {JSON.stringify(v.to)}
              </p>
            ))}
          </details>
        ))}
      </section>
    </main>
  );
}
