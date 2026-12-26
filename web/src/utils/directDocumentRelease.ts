export function releasesWithoutApproval(category?: string, origin?: string) {
  const normalizedCategory = category?.trim().toLowerCase();
  return origin === 'External'
    || normalizedCategory === 'evidence'
    || normalizedCategory === 'template'
    || normalizedCategory === 'templates';
}
