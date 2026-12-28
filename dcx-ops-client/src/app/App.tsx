import { Alert, Anchor, Center, Code, Loader } from '@mantine/core'
import { Suspense } from 'react'
import { Link, Navigate, Route, Routes, useParams } from 'react-router-dom'
import { useConfig } from '../api/hooks'
import type { ConfigResponse } from '../api/types'
import { ErrorNote } from '../components/ErrorNote'
import { Page } from '../components/Page'
import { ProjectReposNote } from '../features/repos/ProjectReposNote'
import { ProjectStatusBar } from '../features/status/ProjectStatusBar'
import { Placeholder } from './Placeholder'
import { generalMenu, projectMenu } from './sections'
import { Shell } from './Shell'

export function App() {
  const config = useConfig()
  if (!config.data) {
    return config.error ? (
      <Page>
        <ErrorNote error={config.error} />
      </Page>
    ) : (
      <Loading />
    )
  }

  return (
    <Routes>
      <Route path="/general/:sectionId?/*" element={<GeneralPage response={config.data} />} />
      <Route path="/projects/:projectId/:sectionId?/*" element={<ProjectPage response={config.data} isRefreshing={config.isFetching} />} />
      <Route path="*" element={<Navigate to="/general" replace />} />
    </Routes>
  )
}

function GeneralPage({ response }: { response: ConfigResponse }) {
  const { sectionId } = useParams()
  const section = generalMenu.find(({ id }) => id === sectionId)
  if (!section) {
    // Without a project there is nothing to show but how to begin.
    const first = response.status !== 'invalid' && response.projectFiles.length === 0 ? 'projects' : 'status'
    return <Navigate to={`/general/${first}`} replace />
  }

  const Section = section.component
  return (
    <Shell config={response.config} menu={generalMenu} base="/general">
      {(response.status === 'invalid' || (response.status === 'missing' && section.id !== 'projects')) && <ConfigNotice response={response} />}
      <Suspense key={section.id} fallback={<Loading />}>
        {Section ? <Section config={response.config} /> : <Placeholder title={section.title} summary={section.summary} />}
      </Suspense>
    </Shell>
  )
}

function ProjectPage({ response, isRefreshing }: { response: ConfigResponse; isRefreshing: boolean }) {
  const { projectId, sectionId } = useParams()
  const project = response.config.projects.find(({ id }) => id === projectId)
  if (!project) {
    // One that was just added or renamed is about to arrive.
    return isRefreshing ? <Loading /> : <Navigate to="/general" replace />
  }

  const section = projectMenu.find(({ id }) => id === sectionId)
  if (!section) {
    return <Navigate to={`/projects/${project.id}/${projectMenu[0].id}`} replace />
  }

  const Section = section.component
  return (
    <Shell config={response.config} menu={projectMenu} base={`/projects/${project.id}`}>
      {section.id !== 'status' && <ProjectStatusBar project={project.id} />}
      <ProjectReposNote key={project.id} config={response.config} project={project} />
      {/* The key gives every project its own page state. */}
      <Suspense key={`${project.id}/${section.id}`} fallback={<Loading />}>
        {Section ? (
          <Section config={response.config} project={project} />
        ) : (
          <Placeholder title={section.title} summary={section.summary} />
        )}
      </Suspense>
    </Shell>
  )
}

function ConfigNotice({ response }: { response: ConfigResponse }) {
  return response.status === 'missing' ? (
    <Alert m="md" mb={0} color="yellow" title="Nothing is set up yet" style={{ flexShrink: 0 }}>
      <Anchor component={Link} to="/general/projects" inherit>
        Getting started
      </Anchor>{' '}
      leads through it on the page. The settings are kept in <Code>{response.path}</Code>, which is made with the first one.
    </Alert>
  ) : (
    <Alert m="md" mb={0} color="red" title="The config cannot be read" style={{ flexShrink: 0 }}>
      <Code>{response.path}</Code>: {response.error}
    </Alert>
  )
}

function Loading() {
  return (
    <Center h="100%" mih={200}>
      <Loader size="sm" />
    </Center>
  )
}
