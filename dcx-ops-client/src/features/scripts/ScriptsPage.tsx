import { Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { NavLink, Route, Routes, useParams } from 'react-router-dom'
import type { AppConfig, ScriptConfig } from '../../api/types'
import { EmptyState } from '../../components/EmptyState'
import { Page } from '../../components/Page'
import { hostOf } from '../remote-sessions/api'
import { SessionsPanel } from '../remote-sessions/SessionsPanel'
import { groupOf } from './api'
import { ScriptJobs } from './ScriptJobs'
import { ScriptRunner } from './ScriptRunner'
import './scripts.css'

interface ScriptsPageProps {
  config: AppConfig
  /** null = the scripts of the General tab. */
  project: string | null
  scripts: ScriptConfig[]
  /** URL of this section. */
  base: string
}

export function ScriptsPage(props: ScriptsPageProps) {
  const { scripts, base } = props
  if (scripts.length === 0) {
    return (
      <Page title="Scripts">
        <EmptyState title="No scripts yet">
          Add them to "scripts" of this tab in the config file; config/example.config.json shows the fields.
        </EmptyState>
      </Page>
    )
  }

  return (
    <Page fill title="Scripts">
      <div className="scripts">
        <ScriptList scripts={scripts} base={base} />
        <div className="scripts-main">
          <Routes>
            <Route index element={<RecentRuns {...props} />} />
            <Route path=":scriptId" element={<SelectedScript {...props} />} />
          </Routes>
        </div>
      </div>
    </Page>
  )
}

function ScriptList({ scripts, base }: Pick<ScriptsPageProps, 'scripts' | 'base'>) {
  const [query, setQuery] = useState('')
  const words = query.toLowerCase().split(/\s+/).filter(Boolean)
  const found = scripts.filter((script) => {
    const text = `${script.name} ${script.id} ${script.description ?? ''} ${groupOf(script)} ${script.host ?? ''} ${script.path}`.toLowerCase()
    return words.every((word) => text.includes(word))
  })
  const groups = [...new Set(found.map(groupOf))]

  return (
    <div className="scripts-list">
      <TextInput
        placeholder="Search scripts"
        aria-label="Search scripts"
        value={query}
        onChange={(event) => setQuery(event.currentTarget.value)}
      />
      <nav aria-label="Scripts">
        {found.length === 0 && (
          <Text c="dimmed" fz="sm" p="xs">
            Nothing found.
          </Text>
        )}
        {groups.map((group) => (
          <section key={group}>
            <Text c="dimmed" fz="xs" fw={600} px="xs" pt="sm" pb={2}>
              {group}
            </Text>
            {found
              .filter((script) => groupOf(script) === group)
              .map((script) => (
                <NavLink key={script.id} to={`${base}/${script.id}`} className="scripts-item" title={script.description ?? undefined}>
                  <span>{script.name}</span>
                  {script.host && <span className="scripts-host">{script.host}</span>}
                </NavLink>
              ))}
          </section>
        ))}
      </nav>
    </div>
  )
}

function SelectedScript({ config, project, scripts }: ScriptsPageProps) {
  const { scriptId } = useParams()
  const script = scripts.find(({ id }) => id === scriptId)
  return script ? (
    <ScriptRunner key={script.id} config={config} project={project} script={script} />
  ) : (
    <EmptyState title="No such script">It is not in the config any more.</EmptyState>
  )
}

function RecentRuns({ config, project, scripts }: ScriptsPageProps) {
  const hosts = [...new Set(scripts.filter(({ runner }) => runner === 'screen').map(({ host }) => hostOf(config, host)))]
  return (
    <>
      <ScriptJobs project={project} title="Recent runs" />
      {hosts.map((host) => (
        <SessionsPanel key={host} config={config} host={host} filter={({ label }) => label.project === project} />
      ))}
    </>
  )
}
