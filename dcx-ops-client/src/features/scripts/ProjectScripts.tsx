import type { ProjectSectionProps } from '../../app/sections'
import { ScriptsPage } from './ScriptsPage'

export default function ProjectScripts({ config, project }: ProjectSectionProps) {
  return <ScriptsPage config={config} project={project.id} scripts={project.scripts} base={`/projects/${project.id}/scripts`} />
}
