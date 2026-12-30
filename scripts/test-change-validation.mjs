// Exercises only the disposable localhost validation stack used by the P-CAR tests.
import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
const XLSX=createRequire(new URL('../web/package.json',import.meta.url))('xlsx');
import { randomUUID } from 'node:crypto';
import { sql, request, account } from './validation-dms.mjs';

const admin = await account('Full Access'),
  quality = await account('Quality'),
  requester = await account('User'),
  owner = await account('User');
const head = await account('Manager'),
  affectedHead = await account('Manager'),
  executive = await account('Top Management'),
  outsider = await account('User');
await account('Auditor'); // Recipient for the isolated email delivery check.
const department = (name) =>
  sql("select item_id from dms_dropdown_items where list_key='department' and label='" + name + "'") ||
  sql(
    "insert into dms_dropdown_items(list_key,label) values ('department','" + name + "') returning item_id",
  );
const support = department('Customer Support'),
  design = department('MOEMS Design'),
  it = department('IT');
const api = async (path, user, method = 'GET', body, expected = 200) =>
  request('/changes' + path, user, method, body, expected);
const originalPolicy = await (await api('/policy', admin)).json();
await api('/policy', owner, 'PUT', originalPolicy, 403);
try {
  await api('/policy', admin, 'PUT', { ...originalPolicy, repeatDays: 5 });
  assert.equal((await (await api('/policy', admin)).json()).repeatDays, 5);
} finally {
  await api('/policy', admin, 'PUT', originalPolicy);
}
const today = new Date().toISOString().slice(0, 10);
const plan = {
  title: 'Acceptance ' + randomUUID(),
  departmentId: support,
  ownerId: owner.id,
  category: 'process_procedure',
  source: 'improvement_idea',
  classification: 'minor',
  affectedDepartmentIds: [design],
  targetDate: today,
  reviewDate: today,
};
for (const key of [
  'purposeBenefit',
  'description',
  'affectedProcesses',
  'affectedDocuments',
  'affectedSystems',
  'affectedCustomers',
  'affectedSuppliers',
  'consequencesRisks',
  'riskRegisterReference',
  'qmsIntegrity',
  'resourcesInformation',
  'responsibilitiesAuthorities',
  'communicationTraining',
  'implementationPlan',
  'effectivenessCriteria',
])
  plan[key] = 'Validation ' + key;
const heads = async (dep, users) => api('/departments/' + dep + '/heads', admin, 'PUT', { users });
await heads(support, [head.id, requester.id]);
await heads(design, [affectedHead.id]);
await api('/departments/' + support + '/heads', owner, 'PUT', { users: [] }, 403);
const create = async (overrides = {}, user = requester) =>
  (await (await api('', user, 'POST', { plan: { ...plan, ...overrides } }, 201)).json()).id;
const detail = async (id, user = quality) => await (await api('/' + id, user)).json();
const decide = async (id, user, action, data = {}, expected = 200) => {
  const { cr } = await detail(id, user);
  return api(
    '/' + id + '/actions/' + action,
    user,
    'POST',
    { version: cr.version, notes: 'Recorded ' + action, ...data },
    expected,
  );
};
await api('', requester, 'POST', { plan: { ...plan, departmentId: it } }, 400);
await api('', requester, 'POST', { plan: { ...plan, departmentId: design, productDesign: true } }, 400);
await api('', executive, 'POST', { plan }, 403);
const external = await create({ departmentId: it, externalReference: 'SW-test' });
await decide(external, admin, 'delete', { notes: '' }, 400);
await decide(external, admin, 'delete');
const product = await create({ departmentId: design, productDesign: true, externalReference: 'ECO-test' });
await decide(product, quality, 'cancel');
await decide(product, admin, 'delete', {}, 403);
const id = await create({ description: '' });
await api('/' + id, outsider, 'GET', undefined, 404);
await api('/' + id, executive, 'GET', undefined, 404);
await api('/' + id, affectedHead);
await decide(id, head, 'submit', {}, 400);
const edit = async (id, user, patch) => {
  const { cr } = await detail(id, user);
  await api('/' + id, user, 'PUT', { version: cr.version, plan: { ...cr, ...patch } });
};
await edit(id, owner, { description: plan.description });
await decide(id, owner, 'submit', {}, 403);
await decide(id, head, 'submit');
await decide(id, quality, 'return', { notes: '' }, 400);
await decide(id, quality, 'return');
await decide(id, admin, 'delete', {}, 403);
await decide(id, head, 'submit');
await decide(id, quality, 'route', { classification: 'minor' });
await decide(id, requester, 'approve', {}, 403);
await decide(id, head, 'approve', { notes: '' }, 400);
await decide(id, head, 'approve');
await edit(id, owner, { description: 'Revised implementation scope' });
assert.equal((await detail(id)).cr.stage, 'minor');
await decide(id, head, 'approve');
await decide(id, owner, 'implement', {}, 400);
const attach = async (id) => {
  const f = new FormData();
  f.append('version', String((await detail(id, owner)).cr.version));
  f.append('file', new Blob(['implementation record']), 'evidence.txt');
  return (await (await api('/' + id + '/attachments', owner, 'POST', f)).json()).id;
};
const removable = await attach(id);
await api(
  '/' + id + '/attachments/' + removable + '?version=' + (await detail(id)).cr.version,
  owner,
  'DELETE',
);
const evidence = await attach(id);
await decide(id, owner, 'implement');
await api(
  '/' + id + '/attachments/' + evidence + '?version=' + (await detail(id)).cr.version,
  owner,
  'DELETE',
  undefined,
  403,
);
await decide(id, quality, 'close', {}, 403);
await decide(id, quality, 'evaluate', {}, 403);
await decide(id, owner, 'evaluate', { notes: 'Met the approved criteria.' });
await decide(id, quality, 'close');
const major = await create({ classification: 'major' });
await api('/' + major, executive);
await decide(major, head, 'submit');
const reviewers = { [design]: affectedHead.id };
await decide(major, quality, 'route', { classification: 'major', reviewers: {} }, 400);
await decide(major, quality, 'route', { classification: 'major', reviewers });
await decide(major, executive, 'approve', {}, 403);
await decide(major, affectedHead, 'review');
await decide(major, executive, 'approve');
await edit(major, owner, { resourcesInformation: 'Updated resources required' });
assert.equal((await detail(major)).cr.stage, 'quality');
await decide(major, head, 'approve', {}, 403);
await decide(major, quality, 'route', { classification: 'major', reviewers });
await decide(major, affectedHead, 'review');
await decide(major, executive, 'approve');
await attach(major);
await decide(major, owner, 'implement');
await decide(major, owner, 'evaluate');
await decide(major, quality, 'further_action', {}, 400);
const follow = await create();
await decide(major, quality, 'further_action', { followUpId: follow });
await decide(follow, admin, 'delete', {}, 409);
await decide(follow, head, 'submit');
await decide(follow, quality, 'route', { classification: 'minor' });
await decide(follow, head, 'reject');
const linkedPcar = sql(
  "select task_id from dms_tasks where task_type='pcar' and status='open' order by created_at desc limit 1",
);
assert.ok(linkedPcar, 'Run P-CAR acceptance fixtures first');
const fromPcar = await (await api('', admin, 'POST', {plan:{...plan,source:'pcar'},pcarId:linkedPcar,fromResponse:true},201)).json();
assert.ok((await detail(fromPcar.id,admin)).pcars.some(p=>p.taskId===linkedPcar));
const link = await create({}, admin);
const { cr } = await detail(link);
await api('/' + link + '/pcars', admin, 'POST', { taskId: linkedPcar, version: cr.version });
assert.ok((await detail(link, admin)).pcars.some((p) => p.taskId === linkedPcar));
assert.ok((await (await api('/for-pcar/' + linkedPcar, admin)).json()).some((c) => c.id === link));
await api('/' + link, admin, 'PUT', { version: cr.version, plan }, 409);
const register = await (await api('?owner=' + owner.id + '&status=closed', quality)).json();
assert.ok(register.rows.some((r) => r.id === id));
assert.ok(register.rows.every((r) => r.status === 'closed'));
for (const format of ['xlsx', 'pdf']) {
  const data = Buffer.from(
    await (await api('/export/' + format + '?owner=' + owner.id + '&status=closed', quality)).arrayBuffer(),
  );
  assert.equal(data.subarray(0, 2).toString(), format === 'pdf' ? '%P' : 'PK');
  if(format==='xlsx'){
    const book=XLSX.read(data,{type:'buffer'});
    const rows=XLSX.utils.sheet_to_json(book.Sheets[book.SheetNames[0]]);
    assert.deepEqual(rows.map(r=>r['CR No.']), register.rows.map(r=>r.number));
    assert.ok(rows.every(r=>r.Status==='closed'));
  }
}
const history = (await detail(id)).history;
for (const action of [
  'CR_SUBMIT',
  'CR_RETURN',
  'CR_APPROVE',
  'CR_ATTACHMENT_UPLOADED',
  'CR_ATTACHMENT_DELETED',
  'CR_IMPLEMENT',
  'CR_EVALUATE',
  'CR_CLOSE',
])
  assert.ok(
    history.some((e) => e.action === action && e.userId && e.createdAt),
    action,
  );
assert.ok(history.some((e) => e.metadata.Changes?.Description?.from === plan.description));
assert.ok(
  Number(
    sql(
      "select count(*) from dms_notifications where change_request_id='" +
        id +
        "' and user_id='" +
        owner.id +
        "'",
    ),
  ) > 0,
);
console.log(
  'Change Request acceptance passed: department routing, visibility, decisions, major and minor revisions, evidence, owner evaluation, Quality outcomes, links, export, notifications and history.',
);
