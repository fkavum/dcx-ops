import type { ExportPart, ExportSummary } from './api'

const count = (number: number, one: string, many = `${one}s`) => `${number} ${number === 1 ? one : many}`

/** Two lines, for the export and for the file that is imported: what is in it, and what is not. */
export function describe(summary: ExportSummary) {
  const leftOut = (part: ExportPart) => summary.omitted.includes(part)
  const inside = [
    `${count(summary.projects, 'project')} with ${count(summary.scripts, 'script')}`,
    count(summary.repos, 'repository', 'repositories'),
    count(summary.hosts, 'host'),
    count(summary.databases, 'database'),
    summary.s3 && 'S3 storage',
    summary.channels > 0 && count(summary.channels, 'notification channel'),
    summary.keys.length > 0 && `ssh keys ${summary.keys.join(', ')}`,
    count(summary.knownHosts, 'trusted host key'),
    summary.alias && `terminal alias ${summary.alias}`,
  ]
  const outside = [
    leftOut('sshKeys') ? 'ssh keys (left out)' : summary.keys.length === 0 && 'ssh keys (there are none)',
    leftOut('s3') ? 'S3 storage (left out)' : !summary.s3 && 'S3 storage (not set up)',
    leftOut('notifications') ? 'notification channels (left out)' : summary.channels === 0 && 'notification channels (none set up)',
    !summary.alias && 'terminal alias (not set)',
  ]
  return { inside: inside.filter(Boolean).join(' · '), outside: outside.filter(Boolean).join(' · ') }
}
