import { describe, expect, it } from 'vitest';
import type { Task, User } from '../types';
import { buildDepartmentReadiness, type ReadinessRequirement } from './isoDepartmentReadiness';

const user = (userId: string, fullName: string, department: string | null): User => ({
  userId, fullName, department, email: `${userId}@example.com`, role: 'User', isActive: true, createdAt: '2026-01-01',
});
const task = (taskId: string, changes: Partial<Task> = {}): Task => ({
  taskId, title: taskId, taskType: 'task', status: 'open', assignedBy: 'quality', priority: 'medium', dueDate: '2026-12-01', tags: [], createdAt: '2026-11-01', ...changes,
});
const requirement = (id: string, departmentFolderId: string, departmentFolderName: string, documentOwnerId: string, changes: Partial<ReadinessRequirement> = {}): ReadinessRequirement => ({
  evidenceRequirementId: id, folderId: `${id}-process`, relatedDocumentId: `${id}-document`, documentTitle: `${id} policy`, documentOwnerId,
  departmentFolderId, departmentFolderName, hasEvidence: false, ...changes,
});

describe('department audit readiness', () => {
  it('counts unlinked open findings under their selected department without an active cycle', () => {
    const fields: Partial<Task> = { taskType: 'pcar', departmentFolderId: 'quality', departmentFolderName: 'Quality' };
    const result = buildDepartmentReadiness([], [task('open', fields), task('cancelled', { ...fields, status: 'cancelled' })], [], [], 'ISO 9001:2015', null, [], [], true);
    expect(result.departments.map(d => [d.name, d.pcarCount])).toEqual([['Quality', 1]]);
    expect(result.departments[0].departmentPcars.map(p => p.taskId)).toEqual(['open']);
  });

  it('groups by covered folder, allowing one user to handle several departments and managers to appear', () => {
    const result = buildDepartmentReadiness(
      [user('tamer', 'Tamer', 'Information Technology'), user('marwan', 'Marwan', 'Management'), user('sales', 'Sales Lead', 'Commercial')],
      [], [],
      [
        requirement('quality', 'quality-root', 'Quality Management', 'tamer', { folderManagerUserIds: ['tamer'] }),
        requirement('strategy', 'strategy-root', 'Strategic Management', 'tamer', { folderManagerUserIds: ['tamer'] }),
        requirement('it', 'it-root', 'IT', 'tamer', { folderManagerUserIds: ['marwan'] }),
        requirement('sales', 'sales-root', 'Marketing and Sales', 'sales', { folderOwnerUserIds: ['sales'] }),
      ],
      'ISO 9001:2015', 'current', [
        { departmentFolderId: 'quality-root', userId: 'tamer' },
        { departmentFolderId: 'strategy-root', userId: 'tamer' },
        { departmentFolderId: 'it-root', userId: 'tamer' },
        { departmentFolderId: 'it-root', userId: 'marwan' },
        { departmentFolderId: 'sales-root', userId: 'sales' },
      ],
    );

    expect(result.departments.map(department => department.name)).toEqual(['IT', 'Marketing and Sales', 'Quality Management', 'Strategic Management']);
    expect(result.departments.find(department => department.name === 'Strategic Management')?.people.find(person => person.user.userId === 'tamer')?.missingRequirements).toHaveLength(1);
    const it = result.departments.find(department => department.name === 'IT')!;
    expect(it.people.find(person => person.user.userId === 'marwan')?.responsibilities).toContain('Folder manager');
    expect(it.people.find(person => person.user.userId === 'marwan')?.responsibilities).not.toContain('Folder owner');
    expect(it.people.find(person => person.user.userId === 'marwan')?.missingRequirements).toHaveLength(1);
    expect(it.people.find(person => person.user.userId === 'tamer')?.responsibilities).toContain('Process document owner');
  });

  it('links work to the right folder and does not duplicate ambiguous tasks across departments', () => {
    const result = buildDepartmentReadiness(
      [user('tamer', 'Tamer', 'Information Technology'), user('marwan', 'Marwan', 'Management')],
      [
        task('strategic-pcar', { taskType: 'pcar', assignedTo: 'tamer', documentId: 'strategy-document', auditStandard: 'ISO 9001:2015', auditCycleId: 'current' }),
        task('old-pcar', { taskType: 'pcar', assignedTo: 'tamer', documentId: 'strategy-document', auditStandard: 'ISO 9001:2015', auditCycleId: 'old' }),
        task('it-task', { assignedTo: 'marwan' }),
        task('ambiguous-task', { assignedTo: 'tamer' }),
      ],
      [{ documentId: 'it-evidence', processFolderId: 'it-process', assignedById: 'marwan', isAssignedToSelectedCycle: true },
        { documentId: 'other-evidence', processFolderId: 'other-process', assignedById: 'marwan', isAssignedToSelectedCycle: true }],
      [
        requirement('strategy', 'strategy-root', 'Strategic Management', 'tamer'),
        requirement('it', 'it-root', 'IT', 'tamer', { folderManagerUserIds: ['marwan'] }),
      ],
      'ISO 9001:2015', 'current', [
        { departmentFolderId: 'strategy-root', userId: 'tamer' },
        { departmentFolderId: 'it-root', userId: 'marwan' },
        { departmentFolderId: 'it-root', userId: 'tamer' },
      ],
    );

    expect(result.departments.find(department => department.name === 'Strategic Management')?.pcarCount).toBe(1);
    const it = result.departments.find(department => department.name === 'IT')!;
    expect([it.taskCount, it.evidenceUploadCount]).toEqual([1, 1]);
    expect(result.unassignedTasks.map(item => item.taskId)).toEqual(['ambiguous-task']);
    expect(result.unassignedPcars).toEqual([]);
  });

  it('maps a department-named group task before using its members, without duplicating the department total', () => {
    const result = buildDepartmentReadiness(
      [user('tamer', 'Tamer', 'Quality Management'), user('marwan', 'Marwan', 'IT')],
      [task('quality-group-task', { assignedToGroupId: 'quality-group', assignedToGroupName: 'Quality Management', assignedToGroupMemberIds: ['tamer', 'marwan'] })], [], [],
      'ISO 9001:2015', 'current', [
        { departmentFolderId: 'quality-root', userId: 'tamer' },
        { departmentFolderId: 'it-root', userId: 'tamer' },
        { departmentFolderId: 'it-root', userId: 'marwan' },
      ],
      [
        { folderId: 'quality-process', departmentFolderId: 'quality-root', departmentFolderName: 'Quality Management' },
        { folderId: 'it-process', departmentFolderId: 'it-root', departmentFolderName: 'IT' },
      ],
    );

    const quality = result.departments.find(department => department.name === 'Quality Management')!;
    expect(quality.taskCount).toBe(1);
    expect(quality.people.find(person => person.user.userId === 'tamer')?.tasks.map(item => item.taskId)).toEqual(['quality-group-task']);
    expect(result.departments.find(department => department.name === 'IT')?.taskCount).toBe(0);
  });

  it('keeps coverage without a valid Procedures department visible as an unmapped gap', () => {
    const result = buildDepartmentReadiness(
      [user('tamer', 'Tamer', null)], [], [],
      [requirement('unknown', '', '', 'tamer')],
      'ISO 9001:2015', 'current', [],
    );

    expect(result.departments).toEqual([]);
    expect(result.unassignedRequirements.map(item => item.evidenceRequirementId)).toEqual(['unknown']);
  });

  it('shows only the responsible users mapped to each department', () => {
    const marwan = { ...user('marwan', 'Marwan Elafifi', 'Information Technology'), email: 'marwan.elafifi@si-ware.com', role: 'Full Access' };
    const tamer = { ...user('tamer', 'Tamer Elsherif', 'Information Technology'), email: 'tamer.elsherif@si-ware.com', role: 'Full Access' };
    const amr = user('amr', 'Amr Mosallamy', 'Strategic Management');
    const salesOwner = user('sales', 'Sales Owner', 'Sales');
    const salesManager = user('sales-manager', 'Sales Manager', 'Sales');
    const result = buildDepartmentReadiness(
      [marwan, tamer, amr, salesOwner, salesManager],
      [task('sales-task', { assignedTo: 'marwan', documentId: 'sales-document' })], [],
      [
        requirement('it', 'it-root', 'IT', 'tamer', { folderManagerUserIds: ['marwan', 'tamer'] }),
        requirement('quality', 'quality-root', 'Quality Management', 'tamer', { folderManagerUserIds: ['marwan', 'tamer'] }),
        requirement('strategy', 'strategy-root', 'Strategic Management', 'tamer', { folderManagerUserIds: ['marwan', 'tamer'] }),
        requirement('sales', 'sales-root', 'Marketing and Sales', 'tamer', { folderOwnerUserIds: ['sales'], folderManagerUserIds: ['marwan', 'tamer', 'sales-manager'] }),
      ],
      'ISO 9001:2015', 'current', [
        { departmentFolderId: 'it-root', userId: 'marwan' },
        { departmentFolderId: 'it-root', userId: 'tamer' },
        { departmentFolderId: 'quality-root', userId: 'tamer' },
        { departmentFolderId: 'strategy-root', userId: 'tamer' },
        { departmentFolderId: 'strategy-root', userId: 'amr' },
        { departmentFolderId: 'sales-root', userId: 'sales' },
        { departmentFolderId: 'sales-root', userId: 'sales-manager' },
      ],
    );

    const names = (departmentName: string) => result.departments.find(department => department.name === departmentName)!.people.map(person => person.user.fullName);
    expect(names('IT')).toEqual(['Marwan Elafifi', 'Tamer Elsherif']);
    expect(names('Quality Management')).toEqual(['Tamer Elsherif']);
    expect(names('Strategic Management')).toEqual(['Amr Mosallamy', 'Tamer Elsherif']);
    expect(names('Marketing and Sales')).toEqual(['Sales Manager', 'Sales Owner']);
    expect(result.departments.find(department => department.name === 'Marketing and Sales')?.missingEvidenceCount).toBe(1);
    expect(result.departments.find(department => department.name === 'Marketing and Sales')?.missingWithoutOwner).toHaveLength(0);
    expect(result.departments.find(department => department.name === 'Marketing and Sales')?.people.every(person => person.missingRequirements.length === 1)).toBe(true);
    expect(result.unassignedTasks.map(item => item.taskId)).toEqual(['sales-task']);
  });

  it('keeps an unmapped document owner out of the roster while retaining the department evidence gap', () => {
    const globalManager = { ...user('global', 'Global Manager', null), role: 'Custom Administrator' };
    const localManager = user('local', 'Local Manager', null);
    const result = buildDepartmentReadiness(
      [globalManager, localManager], [], [],
      [requirement('process', 'department-root', 'Department', 'global', { folderManagerUserIds: ['global', 'local'] })],
      'ISO 9001:2015', 'current', [{ departmentFolderId: 'department-root', userId: 'local' }],
    );
    expect(result.departments[0].people.map(person => person.user.fullName)).toEqual(['Local Manager']);
    expect(result.departments[0].missingEvidenceCount).toBe(1);
  });

  it('shows a selected department and its mapped owners before it has controlled documents', () => {
    const result = buildDepartmentReadiness(
      [user('manager', 'Department Manager', null)], [], [], [], 'ISO 9001:2015', 'current',
      [{ departmentFolderId: 'department-root', userId: 'manager' }],
      [{ folderId: 'empty-process', departmentFolderId: 'department-root', departmentFolderName: 'Department' }],
    );
    expect(result.departments).toHaveLength(1);
    expect(result.departments[0].people.map(person => person.user.fullName)).toEqual(['Department Manager']);
    expect(result.departments[0].requirementCount).toBe(0);
  });
});
