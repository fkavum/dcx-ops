import { ActionIcon, Badge, NavLink as MenuLink, Text, Tooltip, useComputedColorScheme, useMantineColorScheme } from '@mantine/core'
import type { ReactNode } from 'react'
import { Link, NavLink, useParams } from 'react-router-dom'
import { useJobs } from '../api/hooks'
import type { AppConfig } from '../api/types'
import { MutedBadge } from '../features/notifications/MutedBadge'
import { ProjectDot } from '../features/status/ProjectDot'

interface ShellProps {
  config: AppConfig
  menu: { id: string; title: string }[]
  /** URL of the open tab. */
  base: string
  children: ReactNode
}

export function Shell({ config, menu, base, children }: ShellProps) {
  const { projectId, sectionId } = useParams()
  const active = useJobs({ active: true }).data?.length ?? 0

  return (
    <div className="shell">
      <header className="shell-header">
        <Text fw={700} fz="md">
          DCX Ops
        </Text>
        <nav className="shell-tabs" aria-label="Projects">
          <NavLink className="shell-tab" to="/general">
            General
          </NavLink>
          {config.projects.map((project) => (
            // Going from one project to another keeps the section.
            <NavLink
              key={project.id}
              className={project.id === projectId ? 'shell-tab active' : 'shell-tab'}
              to={`/projects/${project.id}${projectId ? `/${sectionId}` : ''}`}
            >
              {project.name}
              <ProjectDot project={project.id} />
            </NavLink>
          ))}
          <Link className="shell-tab" to="/general/projects/new" title="Add a project">
            + Project
          </Link>
        </nav>
        <MutedBadge />
        {active > 0 && (
          <Badge component={Link} to="/general/jobs" color="blue" style={{ cursor: 'pointer' }}>
            {active} running
          </Badge>
        )}
        <ColorSchemeButton />
      </header>
      <nav className="shell-menu" aria-label="Sections">
        {menu.map((section) => (
          <MenuLink
            key={section.id}
            component={Link}
            to={`${base}/${section.id}`}
            label={section.title}
            active={section.id === sectionId}
            style={{ borderRadius: 'var(--mantine-radius-sm)' }}
          />
        ))}
      </nav>
      <main className="shell-content">{children}</main>
    </div>
  )
}

function ColorSchemeButton() {
  const { setColorScheme } = useMantineColorScheme()
  const next = useComputedColorScheme('light') === 'dark' ? 'light' : 'dark'
  return (
    <Tooltip label={`Switch to ${next} mode`}>
      <ActionIcon aria-label={`Switch to ${next} mode`} onClick={() => setColorScheme(next)}>
        {next === 'light' ? '☀' : '☾'}
      </ActionIcon>
    </Tooltip>
  )
}
