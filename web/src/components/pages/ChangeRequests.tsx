import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { ChangePlanForm } from '../changes/ChangePlanForm';
import { ChangeDetail } from '../changes/ChangeDetail';
import {
  changeApi,
  saveFile,
  label,
  message,
  named,
  stageLabel,
  statuses,
  type Options,
  type Register,
} from '../changes/changeModel';

export function ChangeRequests() {
  return (
    <div className="cr-page">
      <ChangeWorkspace />
    </div>
  );
}
function ChangeWorkspace() {
  const { id } = useParams(),
    navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const [options, setOptions] = useState<Options>(),
    [data, setData] = useState<Register>(),
    [error, setError] = useState('');
  const filters = Object.fromEntries(params);
  const update = (key: string, value: string) => {
    const next = new URLSearchParams(params);
    next.delete('page');
    if (value) next.set(key, value);
    else next.delete(key);
    setParams(next);
  };
  const query = params.toString();
  useEffect(() => {
    changeApi<Options>('/options')
      .then(setOptions)
      .catch((e) => setError(message(e)));
  }, []);
  const refresh = useCallback(() => {
    let valid = true;
    if (!id) {
      setData(undefined);
      changeApi<Register>('?' + query)
        .then((r) => {
          if (valid) {
            setData(r);
            setError('');
          }
        })
        .catch((e) => {
          if (valid) setError(message(e));
        });
    }
    return () => {
      valid = false;
    };
  }, [query, id]);
  useEffect(refresh, [refresh]);
  const download = async (format: string) => {
    try {
      saveFile(
        await changeApi<Blob>('/export/' + format + '?' + query, 'GET', undefined, undefined, true),
        'change-register.' + format,
      );
    } catch (e) {
      setError(message(e));
    }
  };
  if (!options) return <p role="status">{error || 'Loading change requests…'}</p>;
  if (id === 'new')
    return (
      <ChangePlanForm
        options={options}
        onCancel={() => navigate('/changes')}
        onSaved={(newId) => navigate('/changes/' + newId)}
      />
    );
  if (id) return <ChangeDetail key={id} id={id} options={options} />;
  const dropdowns = {
    status: statuses,
    category: options.categories,
    source: options.sources,
    classification: ['minor', 'major'],
    department: options.departments,
    owner: options.users,
    overdue: [
      { id: 'true', name: 'Yes' },
      { id: 'false', name: 'No' },
    ],
  };
  return (
    <main className="space-y-5">
      <header className="flex flex-wrap items-center justify-between gap-3">
        <h1 className="page-heading">Change Requests</h1>
        <div className="flex gap-2">
          {options.canCreate && (
            <Link className="cr-primary" to="/changes/new">
              Draft change request
            </Link>
          )}
          <button onClick={() => download('xlsx')}>Export Excel</button>
          <button onClick={() => download('pdf')}>Export PDF</button>
        </div>
      </header>
      {error && <p role="alert">{error}</p>}
      <div className="grid grid-cols-3 gap-3 lg:grid-cols-6">
        {['draft', 'submitted', 'approved', 'implemented', 'overdue', 'closed'].map((s) => (
          <div key={s} className="rounded border p-3">
            <p>{label(s)}</p>
            <strong>
              {data
                ? s === 'overdue'
                  ? data.overdue
                  : (data.counts.find((g) => g.status === s)?.count ?? 0)
                : '…'}
            </strong>
          </div>
        ))}
      </div>
      <div className="grid gap-3 md:grid-cols-4">
        {Object.entries(dropdowns).map(([key, items]) => (
          <label key={key}>
            {label(key)}
            <select
              className="field-control"
              value={filters[key] ?? ''}
              onChange={(e) => update(key, e.target.value)}
            >
              <option value="">All</option>
              {items.map((item) =>
                typeof item === 'string' ? (
                  <option key={item} value={item}>
                    {label(item)}
                  </option>
                ) : (
                  <option key={item.id} value={item.id}>
                    {item.name}
                  </option>
                ),
              )}
            </select>
          </label>
        ))}
      </div>
      {params.has('mine') && <button onClick={() => update('mine', '')}>Clear my open CRs filter</button>}
      <div className="overflow-x-auto">
        <table className="w-full text-left">
          <thead>
            <tr>
              {[
                'CR No.',
                'Title',
                'Department',
                'Owner',
                'Classification',
                'Status',
                'Next decision',
                'Target date',
                'Review date',
              ].map((k) => (
                <th key={k}>{k}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data?.rows.map((r) => (
              <tr key={r.id}>
                <td>
                  <Link to={'/changes/' + r.id}>{r.number}</Link>
                </td>
                <td>{r.title}</td>
                <td>{named(options.departments, r.departmentId)}</td>
                <td>{named(options.users, r.ownerId)}</td>
                <td>{label(r.classification)}</td>
                <td>{label(r.status)}</td>
                <td>{stageLabel[r.stage]}</td>
                <td>{r.targetDate}</td>
                <td>{r.reviewDate}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {data?.total === 0 && <p>No matching change requests.</p>}
      {data && data.total > 50 && (
        <div>
          <button disabled={data.page === 1} onClick={() => update('page', String(data.page - 1))}>
            Previous
          </button>{' '}
          Page {data.page} of {Math.ceil(data.total / 50)}{' '}
          <button
            disabled={data.page * 50 >= data.total}
            onClick={() => update('page', String(data.page + 1))}
          >
            Next
          </button>
        </div>
      )}
    </main>
  );
}
