import { Route, Routes } from 'react-router-dom'
import type { ProjectSectionProps } from '../../app/sections'
import LogSourcesEditor from './edit/LogSourcesEditor'
import { LogBoard } from './LogBoard'

export default function ProjectLogsPage({ config, project }: ProjectSectionProps) {
  return (
    <Routes>
      <Route path="edit" element={<LogSourcesEditor config={config} project={project} />} />
      <Route path="*" element={<LogBoard config={config} project={project} scope={project.id} />} />
    </Routes>
  )
}
