import { featureTargets as t, type LiveGuideSection } from './guideTypes';
import type { PageAccessRoleFlags } from '../../utils/api';

export function auditRecordSections(access: PageAccessRoleFlags, support: string): LiveGuideSection[] {
  return [
    { id: 'audit-records', title: 'Work with journey records', paragraphs: [
      'A journey record contains a title, cycle, stage, target date, status, scope, audit team, department participants and notes. Status choices are **Planned**, **In progress**, **Completed** and **Cancelled**. Changing a status updates the corresponding journey stage.',
      'The journey follows Preparation, Internal Audit, Management Review and External Audit. A status change notifies the selected audit team and participants through the configured notification service.',
      access.canCreatePcars ? 'Your role includes Create PCAR Findings, which is required to create or update a stage record for a standard you can access.' : `Your role does not include Create PCAR Findings, which is required to create or update a stage record. Contact ${support} to request access.`,
      access.canDeleteTasks ? 'Your role includes Delete Tasks / PCARs, which is required to delete an eligible stage record.' : `Your role does not include Delete Tasks / PCARs, which is required to delete a stage record. Contact ${support} to request access.`,
    ], steps: [{ text: 'Review the journey record form.', target: t.registerForm, hint: 'Open a stage record first.' }] },
    { id: 'audit-troubleshooting', title: 'Troubleshoot journey records', bullets: [
      'A record cannot be saved: enter its title and scope, select the correct cycle and date, and check your permission. Some stage status changes require earlier stages to be completed.',
      'A record cannot be deleted: check Delete Tasks / PCARs, the cycle status, and whether linked PCARs or checklist findings require the record to be retained.',
      'The register fails to load: refresh the page. If it continues, contact ' + support + '.',
    ] },
  ];
}

export function cyclePlanSections(access: PageAccessRoleFlags, support: string): LiveGuideSection[] {
  return [
    { id: 'cycle-plan', title: 'Plan the audit cycle', paragraphs: [
      'The **Cycle plan** lists stages for the selected standard and audit cycle. Each row has a start date, due date, planning owner and planning notes. The stage record holds the execution status, scope, team and notes.',
      access.canViewAdminPanel ? 'Your role includes Admin Panel access, which is required to save the cycle plan.' : `Your role does not include Admin Panel access, which is required to save the cycle plan. Contact ${support} to request it.`,
    ], steps: [
      { text: 'Choose an **Audit cycle**.', target: t.planCycle },
      { text: 'Enter a stage start date, then select **Manage record** and save its required title and scope.', target: t.planStages },
      ...(access.canViewAdminPanel ? [{ text: 'Select **Save plan** after saving the stage records.', target: t.planSave }] : []),
    ] },
  ];
}
