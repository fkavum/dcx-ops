import { Anchor, Select } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { GeneralSectionProps } from '../../app/sections'
import { EmptyState } from '../../components/EmptyState'
import { Page } from '../../components/Page'
import { LogBoard } from './LogBoard'

/** Logs of several projects next to each other. */
export default function GeneralLogsPage({ config }: GeneralSectionProps) {
  const [projectId, setProjectId] = useState<string>()
  const project = config.projects.find(({ id }) => id === projectId) ?? config.projects[0]
  if (!project) {
    return (
      <Page title="Logs">
        <EmptyState title="No projects yet">
          Logs of several projects next to each other. First add a project, a service in it, and a log source:{' '}
          <Anchor component={Link} to="/general/projects" inherit>
            getting started
          </Anchor>
          .
        </EmptyState>
      </Page>
    )
  }

  return (
    <LogBoard
      config={config}
      project={project}
      // Not a valid project id, so it cannot meet one.
      scope="_general"
      projectPicker={
        <Select
          aria-label="Project"
          w={150}
          allowDeselect={false}
          data={config.projects.map(({ id, name }) => ({ value: id, label: name }))}
          value={project.id}
          onChange={(value) => value && setProjectId(value)}
        />
      }
    />
  )
}
