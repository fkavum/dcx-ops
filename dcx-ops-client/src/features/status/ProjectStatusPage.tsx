import type { ProjectSectionProps } from '../../app/sections'
import { useStatus } from './api'
import { groupsOfProject, type EntryGroup } from './states'
import { StatusDashboard, type StatusPanel } from './StatusDashboard'

const titles: Record<string, Omit<StatusPanel, 'entries'>> = {
  host: { title: 'Hosts', hint: "The ones its scripts, logs and databases use; a login with the app's own key" },
  database: { title: 'Databases' },
  storage: { title: 'S3', hint: 'Keeps the dumps; shared by all projects' },
  service: { title: 'Services on this PC' },
}

/** What General / Status shows, for one project. */
export default function ProjectStatusPage({ project }: ProjectSectionProps) {
  const groups = groupsOfProject(useStatus().data ?? [], project.id)

  const describe = ({ key, title }: EntryGroup) => {
    if (titles[key]) return titles[key]
    const deployed = project.environments.find(({ name }) => name === title)?.deployed ?? true
    return { title: `Deployed · ${title}`, hint: deployed ? 'Public addresses, checked from this PC' : 'Not deployed yet, says the config: listed, not checked' }
  }
  // In the order of General / Status.
  const rank = ({ key }: EntryGroup) => ['host', 'database', 'storage', 'service'].indexOf(key)

  return (
    <StatusDashboard
      project={project.id}
      panels={groups.sort((a, b) => rank(a) - rank(b)).map((group) => ({ ...describe(group), entries: group.entries }))}
    />
  )
}
