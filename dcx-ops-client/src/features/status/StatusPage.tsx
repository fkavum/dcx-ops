import { Anchor, Table } from '@mantine/core'
import { Link } from 'react-router-dom'
import type { GeneralSectionProps } from '../../app/sections'
import { Panel } from '../../components/Panel'
import { useStatus, type StatusEntry, type StatusGroup } from './api'
import { NotifyMenu } from './NotifyMenu'
import { countOnline, groupsOfProject } from './states'
import { StatusChip } from './StatusChip'
import { StatusDashboard } from './StatusDashboard'

const panels: { groups: StatusGroup[]; title: string; hint?: string }[] = [
  { groups: ['endpoint'], title: 'Deployed', hint: 'Public addresses, checked from this PC' },
  { groups: ['host'], title: 'Hosts', hint: "A login with the app's own key" },
  { groups: ['database', 'storage'], title: 'Databases and storage' },
  { groups: ['service'], title: 'Services on this PC' },
  { groups: ['tool'], title: 'Programs on this PC' },
]

/** Everything at a glance: one line per project, then every item. */
export default function StatusPage({ config }: GeneralSectionProps) {
  const all = useStatus().data ?? []
  const projectName = (id: string) => config.projects.find((project) => project.id === id)?.name ?? id

  // Services of several projects may be the same container, so the project is always named.
  const prefix = ({ item }: StatusEntry) =>
    item.group === 'endpoint' ? `${projectName(item.projects[0])} ${item.environment}` : item.group === 'service' ? projectName(item.projects[0]) : undefined

  return (
    <StatusDashboard
      panels={panels.map(({ groups, ...panel }) => ({ ...panel, entries: all.filter(({ item }) => groups.includes(item.group)) }))}
      prefix={prefix}
    >
      <Panel flush title="Projects" hint="Online of those that are set up. Click for details">
        <ProjectMatrix projects={config.projects} entries={all} />
      </Panel>
    </StatusDashboard>
  )
}

function ProjectMatrix({ projects, entries }: { projects: GeneralSectionProps['config']['projects']; entries: StatusEntry[] }) {
  const rows = projects.map((project) => ({ project, groups: groupsOfProject(entries, project.id) }))
  const titles = new Map(rows.flatMap(({ groups }) => groups.map(({ key, title }) => [key, title])))
  // This PC, the environments, databases, S3, hosts: whichever project names them.
  const rank = (key: string) => ['service', 'env', 'database', 'storage', 'host'].indexOf(key.split('/')[0])
  const keys = [...titles.keys()].sort((a, b) => rank(a) - rank(b))
  return (
    <Table.ScrollContainer minWidth={500}>
      <Table>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Project</Table.Th>
            {keys.map((key) => (
              <Table.Th key={key}>{titles.get(key)}</Table.Th>
            ))}
            <Table.Th ta="right">Notify</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map(({ project, groups }) => (
            <Table.Tr key={project.id}>
              <Table.Td>
                <Anchor component={Link} to={`/projects/${project.id}`} fz="sm">
                  {project.name}
                </Anchor>
              </Table.Td>
              {keys.map((key) => {
                const group = groups.find((candidate) => candidate.key === key)
                return (
                  <Table.Td key={key}>
                    {group && <StatusChip label={`${project.name} ${group.title}`} text={countOnline(group.entries)} entries={group.entries} />}
                  </Table.Td>
                )
              })}
              <Table.Td ta="right">
                <NotifyMenu entries={groups.flatMap((group) => group.entries)} what={project.name} />
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  )
}
