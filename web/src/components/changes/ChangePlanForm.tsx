import { useEffect, useState } from 'react';
import { apiClient } from '../../utils/api';
import { useAuth } from '../../hooks/useAuth';
import {
  blankPlan,
  changeApi,
  externalNotice,
  label,
  message,
  named,
  planningFields,
  type Options,
  type Plan,
  type Pcar,
  type Row,
} from './changeModel';

export function ChangePlanForm({
  options,
  existing,
  pcar,
  onSaved,
  onCancel,
}: {
  options: Options;
  existing?: Row;
  pcar?: Pcar;
  onSaved: (id: string, number: string) => void;
  onCancel: () => void;
}) {
  const { user } = useAuth();
  const [plan, setPlan] = useState<Plan>(
    () =>
      existing ?? {
        ...blankPlan(user?.userId ?? ''),
        ...(pcar ? { title: pcar.title, source: 'pcar' } : {}),
      },
  );
  const [documentChoices, setDocuments] = useState<{ documentId: string; title: string }[]>([]);
  const [audits, setAudits] = useState<{ auditRecordId: string; title: string }[]>([]);
  const [finding, setFinding] = useState(pcar?.taskId ?? '');
  const [findings, setFindings] = useState<Pcar[]>([]);
  const [search, setSearch] = useState('');
  const [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  useEffect(() => {
    apiClient
      .getDocuments()
      .then((r) => setDocuments(r.data ?? []))
      .catch(() => {});
    apiClient
      .getAuditRecords()
      .then((r) => setAudits(r.data ?? []))
      .catch(() => {});
  }, []);
  useEffect(() => {
    if (pcar) return;
    let current = true;
    apiClient
      .getTasks({ register: 'pcar', search, pageSize: 50 })
      .then((r) => {
        if (current) setFindings(r.data ?? []);
      })
      .catch(() => {});
    return () => {
      current = false;
    };
  }, [pcar, search]);
  const field = <K extends keyof Plan>(key: K, value: Plan[K]) => setPlan((p) => ({ ...p, [key]: value }));
  const referenceRequired =
    plan.productDesign ||
    ['IT', 'INFORMATION TECHNOLOGY'].includes(named(options.departments, plan.departmentId).toUpperCase());
  async function save() {
    setBusy(true);
    setError('');
    try {
      if (existing) {
        await changeApi('/' + existing.id, 'PUT', {
          version: existing.version,
          plan,
          pcarId: finding || null,
        });
        onSaved(existing.id, existing.number);
      } else {
        const r = await changeApi<{ id: string; number: string }>('', 'POST', {
          version: 0,
          plan,
          pcarId: finding || null,
          fromResponse: !!pcar,
        });
        onSaved(r.id, r.number);
      }
    } catch (e) {
      setError(message(e));
    } finally {
      setBusy(false);
    }
  }
  return (
    <form
      className="space-y-5 rounded border bg-white p-5 dark:bg-navy-900"
      onSubmit={(e) => {
        e.preventDefault();
        void save();
      }}
    >
      <h2 className="section-heading">{existing ? 'Edit plan' : 'Draft change request'}</h2>
      <label className="block">
        Title
        <input
          className="field-control"
          required
          value={plan.title}
          onChange={(e) => field('title', e.target.value)}
        />
      </label>
      <div className="grid gap-4 md:grid-cols-2">
        {(['departmentId', 'ownerId', 'category', 'source', 'classification'] as const).map((k) => (
          <label key={k}>
            {
              {
                departmentId: 'Department',
                ownerId: 'Change owner',
                category: 'Category',
                source: 'Source',
                classification: 'Classification',
              }[k]
            }
            <select
              className="field-control"
              required={k === 'departmentId' || k === 'ownerId'}
              disabled={existing?.status === 'approved' && k === 'classification'}
              value={plan[k]}
              onChange={(e) => field(k, e.target.value)}
            >
              <option value="">Select</option>
              {(k === 'departmentId'
                ? options.departments
                : k === 'ownerId'
                  ? options.users
                  : (k === 'category'
                      ? options.categories
                      : k === 'source'
                        ? options.sources
                        : ['minor', 'major']
                    ).map((id) => ({ id, name: label(id) }))
              ).map((o) => (
                <option key={o.id} value={o.id}>
                  {o.name}
                </option>
              ))}
            </select>
          </label>
        ))}
      </div>
      <label className="block">
        <input
          type="checkbox"
          checked={plan.productDesign}
          onChange={(e) => field('productDesign', e.target.checked)}
        />{' '}
        Product or design change
      </label>
      {referenceRequired && (
        <p role="note" className="rounded bg-amber-50 p-3 text-amber-900">
          {externalNotice}
        </p>
      )}
      <label className="block">
        External reference {referenceRequired ? '(required)' : '(optional)'}
        <input
          className="field-control"
          required={referenceRequired}
          value={plan.externalReference}
          onChange={(e) => field('externalReference', e.target.value)}
        />
      </label>
      <fieldset>
        <legend>Affected departments</legend>
        <div className="flex flex-wrap gap-3">
          {options.departments.map((d) => (
            <label key={d.id}>
              <input
                type="checkbox"
                checked={plan.affectedDepartmentIds.includes(d.id)}
                onChange={(e) =>
                  setPlan({
                    ...plan,
                    noOtherDepartments: false,
                    affectedDepartmentIds: e.target.checked
                      ? [...plan.affectedDepartmentIds, d.id]
                      : plan.affectedDepartmentIds.filter((id) => id !== d.id),
                  })
                }
              />{' '}
              {d.name}
            </label>
          ))}
        </div>
        <label>
          <input
            type="checkbox"
            checked={plan.noOtherDepartments}
            onChange={(e) =>
              setPlan({ ...plan, noOtherDepartments: e.target.checked, affectedDepartmentIds: [] })
            }
          />{' '}
          No other departments affected
        </label>
      </fieldset>
      <div className="grid gap-4 md:grid-cols-2">
        {(Object.keys(planningFields) as (keyof typeof planningFields)[]).map((k) => (
          <label key={k}>
            {planningFields[k]}
            <textarea className="field-control" value={plan[k]} onChange={(e) => field(k, e.target.value)} />
          </label>
        ))}
        {(['targetDate', 'reviewDate'] as const).map((k) => (
          <label key={k}>
            {k === 'targetDate' ? 'Implementation target date' : 'Effectiveness review date'}
            <input
              className="field-control"
              type="date"
              value={plan[k] ?? ''}
              onChange={(e) => field(k, e.target.value || null)}
            />
          </label>
        ))}
        <label>
          Linked document
          <select
            className="field-control"
            value={plan.documentId ?? ''}
            onChange={(e) => field('documentId', e.target.value || null)}
          >
            <option value="">Select document</option>
            {documentChoices.map((d) => (
              <option key={d.documentId} value={d.documentId}>
                {d.title}
              </option>
            ))}
          </select>
        </label>
        <label>
          Linked audit or management review
          <select
            className="field-control"
            value={plan.auditRecordId ?? ''}
            onChange={(e) => field('auditRecordId', e.target.value || null)}
          >
            <option value="">Select record</option>
            {audits.map((a) => (
              <option key={a.auditRecordId} value={a.auditRecordId}>
                {a.title}
              </option>
            ))}
          </select>
        </label>
      </div>
      {pcar ? (
        <p>Linked P-CAR: {pcar.findingNumber ?? pcar.title}</p>
      ) : (
        <fieldset>
          <legend>Link a P-CAR</legend>
          <input
            aria-label="Search findings"
            className="field-control"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
          <select
            aria-label="Finding"
            className="field-control"
            value={finding}
            onChange={(e) => setFinding(e.target.value)}
          >
            <option value="">Select finding</option>
            {findings.map((f) => (
              <option key={f.taskId} value={f.taskId}>
                {f.findingNumber} {f.title}
              </option>
            ))}
          </select>
        </fieldset>
      )}
      {error && <p role="alert">{error}</p>}
      <button className="btn-primary" disabled={busy}>
        {existing ? 'Save revised plan' : 'Save draft'}
      </button>{' '}
      <button className="btn-secondary" type="button" onClick={onCancel}>
        Cancel editing
      </button>
    </form>
  );
}
