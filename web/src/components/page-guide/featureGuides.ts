import type { PageAccessRoleFlags } from '../../utils/api';
import { auditRecordSections, cyclePlanSections } from './auditPlanGuide';
import { isoReadinessSections } from './isoReadinessGuide';
import { featureTargets as t, type GuideSnapshot, type LiveGuideSection } from './guideTypes';

export function featureSections(key: string, snapshot: GuideSnapshot | null, access: PageAccessRoleFlags, support: string): LiveGuideSection[] {
  const now = (paragraphs: string[], actions?: GuideSnapshot['actions']): LiveGuideSection => ({ id: 'right-now', title: 'Right now', paragraphs, actions });
  if (key === 'iso-workspace' || key === 'iso-readiness' || key === 'iso27001') {
    const planVisible = key === 'iso27001' || access.canViewIso9001AuditPlan;
    const workspace: LiveGuideSection[] = key === 'iso-readiness' ? [] : [{ id: 'workspace-tabs', title: 'Choose a workspace tab', paragraphs: [planVisible ? `Select **Readiness** to review evidence and work. Select **${key === 'iso27001' ? 'Audit plan' : 'Audit plan & register'}** to work with the cycle plan and stage records.` : 'Your role does not include the ISO 9001 Audit Plan & Register permission. Contact ' + support + ' to request it.'], steps: [
      { text: 'Open **Readiness**.', target: t.workspaceReadiness, hint: 'Readiness is already displayed.' },
      ...(planVisible ? [{ text: `Open **${key === 'iso27001' ? 'Audit plan' : 'Audit plan & register'}**.`, target: t.workspacePlan }] : []),
    ] }];
    if (snapshot?.page === 'audit-plan') {
      const s = snapshot.state;
      return [now([`You are viewing the **${s.standard}** cycle plan. ${s.cycleName ? `Selected cycle: ${s.cycleName}.` : 'No audit cycle is selected.'} ${s.stageCount} stages are displayed.${s.recordOpen ? ' A stage record is open.' : ''}`]), ...workspace, ...cyclePlanSections(access, support), ...auditRecordSections(access, support)];
    }
    const state = snapshot?.page === 'readiness' ? snapshot.state : null;
    const standard = state?.standard ?? (key === 'iso27001' ? 'ISO 27001:2022' : 'ISO 9001:2015');
    const visibility = access.canViewAllIsoReadiness || access.bypassFolderPermissions ? 'Your role can view all ISO department readiness.' : 'Your department readiness is limited by your DMS group membership.';
    const summary = !state || state.loading ? 'Loading readiness…' : state.loadError ? 'Some readiness data did not load. Refresh the page and contact ' + support + ' if it continues.' : !state.activeCycle ? `No active ${standard} audit cycle is selected.` : `Active-cycle PCARs: ${state.openPcars ?? 'unavailable'}; unfinished tasks: ${state.openTasks ?? 'unavailable'}; active-cycle evidence: ${state.evidence ?? 'unavailable'}; processes without evidence: ${state.gaps ?? 'unavailable'}.`;
    return [now([summary, visibility, ...(state?.departmentSearch ? [`Department search: “${state.departmentSearch}”.`] : [])], state?.departmentSearch ? snapshot?.actions : undefined), ...workspace, ...isoReadinessSections(standard)];
  }
  if (key === 'audits') {
    const s = snapshot?.page === 'audit-register' ? snapshot.state : null;
    return [now([s ? `Selected standard: ${s.standard}. The history list currently displays ${s.recordCount} records. ${s.editing ? 'You are editing a record.' : 'The new-record form is displayed.'}` : 'The journey register is opening.']),
      { id: 'register', title: 'Find and export records', paragraphs: ['Select the **ISO standard** to choose the register. Select a record in journey history to open it. **Excel pack** exports the displayed records; **Print / PDF** opens the browser print dialog.'], steps: [{ text: 'Review the journey history.', target: t.registerHistory, hint: 'Journey history is shown in the standalone register.' }] },
      ...auditRecordSections(access, support)];
  }
  if (key === 'history') {
    const s = snapshot?.page === 'history' ? snapshot.state : null;
    const canImport = s?.canImport ?? access.canImportHistoricalPcars;
    const canPromote = s?.canPromote ?? (access.canImportHistoricalPcars && access.canManageAllTasks);
    const summary = !s || s.loading ? 'Loading historical PCAR records…' : `The page currently shows ${s.count} matching records; ${s.shown} shown on page ${s.page}.${s.search ? ` Search: “${s.search}”.` : ''}${s.owner ? ` Owner: ${s.owner}.` : ''}${s.detailsOpen ? ' Record details are open.' : ''}`;
    return [now([summary, access.canViewAllHistoricalPcars ? 'Your role can view all historical PCAR records.' : 'You can view historical PCAR records linked to you.'], s && !s.loading && s.count === 0 ? snapshot?.actions : undefined),
      { id: 'about-history', title: 'Understand the archive', paragraphs: ['Historical PCAR Archive contains records imported from the previous system. Original historical owner names are preserved. Open a record to read its details.', 'Moving an eligible open record creates a live RCA task for its linked owner and marks the historical record as moved. The original historical content is retained.'] },
      { id: 'find-history', title: 'Find a record', steps: [{ text: 'Search by ID, subject, owner, requester or category.', target: t.historySearch }, { text: 'Choose an owner, sort order and page to narrow or browse results.', target: t.historyOwner }, ...(s && s.shown > 0 ? [{ text: 'Select a record to read its details.', target: t.historyList }] : [{ text: 'Select a record to read its details when records are displayed.' }])] },
      { id: 'history-actions', title: 'Import or move records', paragraphs: [canImport ? 'You can use **Import history** to preview an .xls or .xlsx export and confirm the import. Existing Request IDs are skipped.' : `Your role does not include Import Historical PCARs. Contact ${support} to request it.`, canPromote ? 'You can use **Move eligible open PCARs** to create live RCA tasks for eligible records with active linked owners. Records already moved are skipped.' : `Moving eligible records requires Import Historical PCARs and Manage All Tasks / PCARs. Contact ${support} to request access.`], steps: [
        ...(canImport ? [{ text: 'Choose **Import history**.', target: t.historyImport }] : []),
        ...(canPromote ? [{ text: 'Choose **Move eligible open PCARs**.', target: t.historyPromote }] : []),
      ] },
      { id: 'history-troubleshooting', title: 'Troubleshoot the archive', bullets: ['If no records match, clear the search and owner filter. An empty list can also follow a load error; refresh the page.', 'If an import fails, check that the workbook contains Request ID, Subject and Technician columns.'] },
    ];
  }
  if (key === 'policy') {
    const s = snapshot?.page === 'reminder-policy' ? snapshot.state : null;
    return [now([!s || s.loading ? 'Loading reminder policy…' : `The form currently shows automatic reminders ${s.enabled ? 'enabled' : 'disabled'}. Checked stage switches: ${s.enabledStages.length ? s.enabledStages.join(', ') : 'none'}. The two before-due settings are ${s.firstDays} and ${s.secondDays} days. These are the displayed form values; save changes to apply them.`]),
      { id: 'policy-about', title: 'Understand automatic reminders', paragraphs: ['This policy controls automatic Task and PCAR reminders. It is separate from reminders created on the **Reminders** page.', 'The stages are **When created**, two **Before due date** stages, **On due date** and **When overdue**. Days before the due date are editable for the two before-due stages. Delivery also depends on the DMS notification configuration.'] },
      { id: 'policy-change', title: 'Change the policy', steps: [{ text: 'Choose **Enable automatic reminders**.', target: t.policyEnable }, { text: 'Enable stages, set their days and choose recipients.', target: t.policyStages }, { text: 'Select **Save reminder policy**.', target: t.policySave }], paragraphs: ['Choose recipients from the assignee or group members, linked-folder owner, direct manager for work without a linked item, and individually selected Quality and Full Access users.'] },
      { id: 'policy-errors', title: 'Troubleshoot the policy', bullets: ['If the policy or users fail to load, refresh the page before relying on the values shown. Contact ' + support + ' if it continues.', 'If a selected recipient group is empty, check that active users of that role exist.'] },
    ];
  }
  if (key === 'programme') {
    const s = snapshot?.page === 'audit-programme' ? snapshot.state : null;
    return [now([s ? `The page currently displays ${s.count} cycles. The create form is set to ${s.standard}.${s.editing ? ' An existing cycle setup is open.' : ''}` : 'The audit programme page is opening.']),
      { id: 'programme-about', title: 'Understand audit cycles', paragraphs: ['An audit cycle identifies the standard, dates, evidence ID year, covered process folders and responsible people used by readiness and evidence coverage. Historical cycles are read-only.'] },
      { id: 'programme-create', title: 'Create a cycle', steps: [{ text: 'Enter **Cycle name**, **Standard**, **Start date**, **End date** and **Evidence ID year**.', target: t.cycleCreate }, { text: 'Select covered folders and responsible people, then choose **Create cycle with setup**.' }], paragraphs: ['ISO 27001 cycles must run from 1 January through 31 December of the same year.'] },
      { id: 'programme-existing', title: 'Manage existing cycles', steps: [{ text: 'Use **Manage folders & owners** on a non-historical cycle to change its setup.', target: t.cycleList }, { text: 'Use **Set active only**, **Start journey** or **Start preparation** where displayed.' }] },
      { id: 'programme-errors', title: 'Troubleshoot cycles', bullets: ['If the list is unexpectedly empty after a load error, refresh the page and contact ' + support + ' if it continues.', 'If creation is unavailable, check the required fields, date order, four-digit Evidence ID year and ISO 27001 date rule.', 'If a responsible person is unavailable, check that the user is active and eligible for the selected folder.'] },
    ];
  }
  return [];
}
