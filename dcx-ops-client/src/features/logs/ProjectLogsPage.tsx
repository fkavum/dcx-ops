import type { ProjectSectionProps } from '../../app/sections'
import { LogBoard } from './LogBoard'

export default function ProjectLogsPage({ config, project }: ProjectSectionProps) {
  return <LogBoard config={config} project={project} scope={project.id} />
}
