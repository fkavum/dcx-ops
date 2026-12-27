import { ActionIcon, Anchor, Text } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useAutoCheck, useCheck, useStatus } from './api'
import { countOnline, formatAge, groupsOfProject } from './states'
import { StatusChip } from './StatusChip'
import { useNow } from './useNow'

/** One line above the other sections of a project. */
export function ProjectStatusBar({ project }: { project: string }) {
  useAutoCheck({ project })
  const now = useNow()
  const check = useCheck()
  const groups = groupsOfProject(useStatus().data ?? [], project)
  const entries = groups.flatMap((group) => group.entries)
  if (entries.length === 0) return null

  // The oldest answer: nothing in the line is older than this.
  const oldest = entries.every(({ result }) => result) ? entries.map(({ result }) => result!.checkedAt).sort()[0] : undefined
  return (
    <div className="status-bar" role="group" aria-label="Project status">
      {groups.map((group) => (
        <span key={group.key} className="status-bar-group">
          <Text fz="xs" c="dimmed" span>
            {group.title}
          </Text>
          <StatusChip label={group.title} text={countOnline(group.entries)} entries={group.entries} />
        </span>
      ))}
      <Anchor component={Link} to={`/projects/${project}/status`} fz="xs">
        Details
      </Anchor>
      <Text fz="xs" c="dimmed" span ml="auto">
        {oldest ? `checked ${formatAge(oldest, now)}` : 'not checked yet'}
      </Text>
      <ActionIcon size="sm" aria-label="Check this project again" title="Check again" loading={entries.some(({ checking }) => checking)} onClick={() => check.mutate({ project })}>
        ↻
      </ActionIcon>
    </div>
  )
}
