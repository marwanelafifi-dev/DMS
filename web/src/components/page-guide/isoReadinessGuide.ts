import { featureTargets as t, type LiveGuideSection } from './guideTypes';

export function isoReadinessSections(standard: string): LiveGuideSection[] {
  return [
    { id: 'about-readiness', title: 'Understand readiness', paragraphs: [
      `This page shows ${standard} readiness for the active audit cycle, including evidence coverage, visible tasks and PCAR findings.`,
      '**Open cycle PCARs** counts open findings for the active cycle. **Unfinished DMS tasks** counts visible unfinished tasks. **Active-cycle evidence** counts assigned evidence. **Processes without evidence** counts uncovered requirements. A dash means a value is unavailable or has no applicable cycle or requirements.',
    ], steps: [{ text: 'Review the readiness totals and use their links to open the relevant registers.', target: t.readinessSummary }] },
    { id: 'departments', title: 'Review department evidence', paragraphs: [
      '**Department readiness** shows the departments available to you, their responsible people, evidence gaps, uploads, tasks and PCARs. Search for a department or user, expand a department, and open an item to review it.',
      'A shared evidence gap can appear under more than one responsible person; department totals count a required document once. A person with zero uploads is not automatically missing evidence.',
      'Readiness uses evidence in **Evidences** folders under Corporate / QMS / Procedures; OLD DMS is excluded and the two standards use separate evidence scopes.',
      'The active cycle and its covered folders and responsible people are configured in Admin Panel → Audit Programme. Evidence links associate evidence with process documents; an evidence file can have more than one link.',
    ], steps: [{ text: 'Find **Department readiness**.', target: t.readinessDepartments }, { text: 'Use **Search department or user** to narrow the department list.', target: t.readinessSearch }] },
    { id: 'readiness-troubleshooting', title: 'Troubleshoot readiness', bullets: [
      'A value shows a dash: check whether an active audit cycle and requirements exist, or whether the page reports a load failure.',
      'A department is missing: check your department access and the cycle’s covered folders and responsible-person mapping.',
      'Data could not be loaded: refresh the page. If it continues, contact support.',
    ] },
  ];
}
