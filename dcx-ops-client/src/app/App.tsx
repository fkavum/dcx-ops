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
      <Route path="/projects/:projectId/:sectionId?/*" element={<ProjectPage response={config.data} />} />
      <Route path="*" element={<Navigate to="/general" replace />} />
    </Routes>
  )
}

function GeneralPage({ response }: { response: ConfigResponse }) {
  const { sectionId } = useParams()
  const section = generalMenu.find(({ id }) => id === sectionId)
  if (!section) {
    return <Navigate to={`/general/${generalMenu[0].id}`} replace />
  }

  const Section = section.component
  return (
    <Shell config={response.config} menu={generalMenu} base="/general">
      {response.status !== 'ok' && <ConfigNotice response={response} />}
      <Suspense key={section.id} fallback={<Loading />}>
        {Section ? <Section config={response.config} /> : <Placeholder title={section.title} summary={section.summary} />}
      </Suspense>
    </Shell>
  )
}

function ProjectPage({ response }: { response: ConfigResponse }) {
  const { projectId, sectionId } = useParams()
  const project = response.config.projects.find(({ id }) => id === projectId)
  if (!project) {
    return <Navigate to="/general" replace />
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
    <Alert m="md" mb={0} color="yellow" title="No config yet" style={{ flexShrink: 0 }}>
      Copy <Code>{response.examplePath}</Code> to <Code>{response.path}</Code> and fill in your hosts and projects. The app
      picks the file up by itself. With an export of another PC:{' '}
      <Anchor component={Link} to="/general/settings/import" inherit>
        import it
      </Anchor>
      .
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
