import type { ExportSummary } from './api'

/** One line, for the export and for the file that is imported. */
export function describe(summary: ExportSummary) {
  return [
    `${summary.projects} projects with ${summary.scripts} scripts`,
    `${summary.repos} repositories`,
    `${summary.hosts} hosts`,
    `${summary.databases} databases`,
    summary.s3 ? 'S3 storage' : 'no S3 storage',
    summary.keys.length > 0 ? `ssh keys ${summary.keys.join(', ')}` : 'no ssh keys',
    `${summary.knownHosts} trusted host keys`,
    summary.alias ? `terminal alias ${summary.alias}` : 'no terminal alias',
  ].join(' · ')
}
