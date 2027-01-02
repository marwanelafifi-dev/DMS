// Integration test for the disposable pcar_validation_151 copy and its loopback UI.
import assert from 'node:assert/strict';
import {pbkdf2Sync, randomBytes, randomUUID} from 'node:crypto';
import {execFileSync} from 'node:child_process';

const base = 'http://127.0.0.1:18151/api';
const database = 'pcar_validation_151';
function sql(statement) {
  return execFileSync('docker', ['exec', '-i', 'dms-postgres-1', 'sh', '-c',
    'psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d ' + database],
    {input: statement, encoding: 'utf8'}).trim();
}
assert.equal(sql('select current_database()'), database);
async function request(path, user, method, body, expected = 200) {
  const isFile = body instanceof FormData;
  const res = await fetch(base + path, {method, headers: {
    ...(user ? {Authorization: 'Bearer ' + user.token} : {}),
    ...(body && !isFile ? {'Content-Type': 'application/json'} : {}),
  }, body: isFile ? body : body ? JSON.stringify(body) : undefined});
  assert.equal(res.status, expected, method + ' ' + path + ' returned ' + res.status);
  return res;
}
async function account(role) {
  const id = randomUUID();
  const email = id + '@example.invalid';
  const password = randomUUID() + 'aA9!';
  // Seed only this disposable database, using its locally generated account credential.
  const salt = randomBytes(16);
  const hash = pbkdf2Sync(password, salt, 100_000, 32, 'sha256');
  const stored = ['V1', 100_000, salt.toString('base64'), hash.toString('base64')].join('.');
  sql("insert into dms_users(user_id,email,full_name,role,password_hash) values ('" + id + "','" + email + "','PCAR validation','" + role + "','" + stored + "')");
  const res = await request('/auth/login', null, 'POST', {email,password});
  return {id, token: (await res.json()).data.token};
}
export {sql,request,account};
