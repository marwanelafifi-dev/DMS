import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {sql,request,account} from './validation-dms.mjs';
const admin = await account('Full Access');
const quality = await account('Quality');
let parent = 'null';
for (const name of ['Corporate','QMS','Procedures','Validation department']) {
  const folder = sql("select folder_id from dms_folders where parent_folder_id is not distinct from " + parent + " and name='" + name + "' limit 1") ||
    sql("insert into dms_folders(parent_folder_id,name,owner_id) values (" + parent + ",'" + name + "','" + admin.id + "') returning folder_id");
  parent = "'" + folder + "'";
}
const departmentFolderId = parent.slice(1,-1);
const payload = {title:'Validation ' + randomUUID(),sourceType:'customer_complaint',departmentFolderId,assignedToId:admin.id,
  dueDate:'2027-02-01',findingSeverity:'minor_ncr'};
const raise = async () => (await (await request('/tasks/pcar',admin,'POST',payload,201)).json()).data.taskId;
await request('/tasks/pcar',admin,'POST',{...payload,sourceType:'audit'},400);
await request('/tasks/pcar',admin,'POST',{...payload,departmentFolderId:null},400);
const id = await raise();
const path = '/tasks/' + id;
await request(path,admin,'PUT',{status:'completed'},400);
await request(path,admin,'PUT',{taskType:'review'},400);
await request(path,admin,'PUT',{dueDate:'2027-02-07'});
const response = {rca:'A process definition lacked the required review.', correction:'Corrected output and reviewed consequences.',
  preventiveActions:'Updated review instructions.',targetDate:'2027-02-08',response:{similarElsewhere:false,riskUpdate:'not_needed',qmsChangeNeeded:false}};
await request(path+'/submit-pcar',admin,'POST',response,400);
const file = new FormData();
file.append('file',new Blob(['Validation evidence']), 'validation.txt');
const attachment = (await (await request(path+'/attachments',admin,'POST',file)).json()).data.attachmentId;
await request(path+'/submit-pcar',admin,'POST',{...response,response:{}},400);
await request(path+'/submit-pcar',admin,'POST',response);
await request(path+'/verify-pcar',admin,'POST',{approve:true,effectiveness:'effective'},403);
await request(path+'/attachments',admin,'POST',file,409);
await request(path+'/attachments/'+attachment,admin,'DELETE',undefined,409);
await request(path+'/verify-pcar',quality,'POST',{approve:false,effectiveness:'ineffective',notes:'Clarify evidence.'});
await request(path,admin,'DELETE',{reason:'Previously submitted'},409);
await request(path+'/submit-pcar',admin,'POST',response);
await request(path+'/verify-pcar',quality,'POST',{approve:true,effectiveness:'effective'});
for (const format of ['xlsx','pdf']) {
  const res = await request('/tasks/pcar/export/'+format+'?sourceType=customer_complaint&search='+encodeURIComponent(payload.title),quality,'GET');
  const bytes = Buffer.from(await res.arrayBuffer());
  assert.equal(bytes.subarray(0,2).toString(),format==='xlsx'?'PK':'%P');
}
const cancelled = '/tasks/'+await raise();
await request(cancelled+'/cancel-pcar',quality,'POST',{reason:' '},400);
await request(cancelled+'/cancel-pcar',quality,'POST',{reason:'Duplicate finding.'});
await request(cancelled,admin,'DELETE',{reason:'Retain cancelled finding'},400);
const deletion = await raise();
await request('/tasks/'+deletion,quality,'DELETE',{reason:'test'},403);
await request('/tasks/'+deletion,admin,'DELETE',{reason:' '},400);
await request('/tasks/'+deletion,admin,'DELETE',{reason:'Raised in error.'});
assert.equal(sql("select count(*) from dms_audit_trails where action='TASK_DELETED' and metadata->>'TaskId'='"+deletion+"' and metadata->>'Reason'='Raised in error.'"),'1');
assert.equal(sql("select count(*) from dms_audit_trails where action='PCAR_SUBMITTED' and metadata->>'TaskId'='"+id+"' and metadata->'Changes'->'Status'->>'from'='open'"),'2');
const group = randomUUID();
sql("insert into dms_groups(group_id,name) values ('"+group+"','PCAR test group')");
sql("insert into dms_group_members(group_member_id,group_id,user_id) values ('"+randomUUID()+"','"+group+"','"+quality.id+"')");
const grouped = '/tasks/'+await raise();
await request(grouped,admin,'PUT',{assignedToGroupId:group});
await request(grouped+'/attachments',admin,'POST',file);
await request(grouped+'/submit-pcar',admin,'POST',response);
await request(grouped+'/verify-pcar',quality,'POST',{approve:true,effectiveness:'effective'},403);
await request(grouped+'/cancel-pcar',quality,'POST',{reason:'Group assignment test complete.'});
assert.equal(sql("select count(*) from dms_task_attachments where task_id='"+grouped.slice(7)+"'"),'1');

sql("insert into dms_folder_permissions(folder_id,user_id,role) values ('"+departmentFolderId+"','"+quality.id+"','Reader')");
const documentId = sql("insert into dms_documents(folder_id,title,owner_id,status) values ('"+departmentFolderId+"','Validation document','"+admin.id+"','released') returning document_id");
const linked = (await (await request('/tasks/pcar',admin,'POST',{...payload,documentIds:[documentId]},201)).json()).data.taskId;
const revision = new FormData();
revision.set('file',new Blob(['Updated controlled document']), 'revision.txt');
revision.set('versionLabel','Revision B');
revision.set('pcarId',linked);
const version = (await (await request('/documents/'+documentId+'/upload',admin,'POST',revision)).json()).data.versionId;
const batch = sql("insert into dms_approvals(created_by) values ('"+admin.id+"') returning approval_id");
sql("insert into dms_approval_documents(approval_id,document_id,version_id) values ('"+batch+"','"+documentId+"','"+version+"')");
const item = '/approvals/'+batch+'/documents/'+documentId;
const view = async () => (await (await request(item,quality,'GET')).json()).data;
assert.equal((await view()).linkedTask.taskId,linked);
assert.ok((await view()).linkedTask.findingNumber);
await request(item+'/qa-accept',quality,'POST',{},400);
const accept = item+'/pcars/'+linked+'/versions/';
await request(accept+randomUUID()+'/accept',quality,'POST',{},409);
await request(accept+version+'/accept',admin,'POST',{},403);
await request(accept+version+'/accept',quality,'POST',{});
assert.equal((await view()).blocked,false);
await request(item+'/qa-accept',quality,'POST',{});
assert.equal(sql("select status from dms_tasks where task_id='"+linked+"'"),'open');
console.log('PCAR validation passed: linked revision approval, group independence, source, response, dates, evidence, independent return and close, exports, cancellation, deletion and audit history.');
