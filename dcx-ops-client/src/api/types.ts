// Twins of the backend's core types (Src/Core and the Jobs feature). A feature's own types live in its folder.
// Missing values arrive as null. Times are ISO strings in UTC.

// ---- config: Core/Config/AppConfig.cs; fields are documented there and in config/example.config.json ----

export type HostKind = 'local' | 'remote' | 'git'

export interface HostConfig {
  name: string
  kind: HostKind
  sshAlias: string | null
  /** sshAlias, or the name when that is not set. */
  alias: string
  address: string | null
  port: number
  user: string | null
  description: string | null
  /** Name of an ssh key; empty: the default one. */
  key: string | null
  /** The projects folder on that host. */
  projectsRoot: string | null
}

export interface LogSourceConfig {
  name: string
  type: 'docker' | 'file'
  host: string | null
  container: string | null
  path: string | null
}

export interface ServiceConfig {
  name: string
  container: string | null
  ports: number[]
  logSources: LogSourceConfig[]
}

export type ScriptRole = 'tool' | 'runDocker' | 'runManual' | 'stop' | 'logs' | 'sync'

export interface ScriptArgConfig {
  name: string
  label: string | null
  help: string | null
  type: 'text' | 'choice' | 'flag' | 'extra' | 'fixed'
  format: string
  required: boolean
  default: string | null
  choices: string[]
}

export interface ScriptConfig {
  id: string
  name: string
  description: string | null
  role: ScriptRole
  group: string | null
  path: string
  windowsPath: string | null
  workingDirectory: string | null
  host: string | null
  runner: 'process' | 'screen'
  confirm: boolean
  args: ScriptArgConfig[]
  /** Values are masked. */
  env: Record<string, string>
}

export interface ProjectConfig {
  id: string
  name: string
  rootPath: string
  services: ServiceConfig[]
  scripts: ScriptConfig[]
  /** Names of mysqlTargets. */
  databases: string[]
  environments: EnvironmentConfig[]
  repos: RepoConfig[]
  /** Folders of repositories listed elsewhere that this project needs too. */
  sharedRepos: string[]
}

export interface RepoConfig {
  /** Relative to projectsRoot. */
  folder: string
  url: string
  branch: string | null
  submodules: boolean
}

export interface EnvironmentConfig {
  name: string
  deployed: boolean
  endpoints: { name: string; kind: 'http' | 'tcp'; url: string | null; address: string | null; expectedStatus: number | null }[]
}

export interface MysqlTargetConfig {
  name: string
  mode: 'direct' | 'container'
  host: string | null
  container: string | null
  address: string
  port: number
  database: string
  user: string
  /** Masked. */
  password: string | null
  /** The group it is shown in; empty: chosen from the host. */
  environment: string | null
  /** First folder of its dumps; empty: from the container or the address. */
  server: string | null
  protected: boolean
}

export interface S3Config {
  endpoint: string
  region: string
  bucket: string
  /** Masked. */
  accessKey: string | null
  /** Masked. */
  secretKey: string | null
  prefix: string
  forcePathStyle: boolean
}

export interface AppConfig {
  /** The folder of this PC that relative paths start from. */
  projectsRoot: string
  hosts: HostConfig[]
  projects: ProjectConfig[]
  /** What belongs to no single project. */
  general: { rootPath: string; scripts: ScriptConfig[]; repos: RepoConfig[] }
  mysqlTargets: MysqlTargetConfig[]
  databaseViewer: { pageSize: number; maxRows: number; timeoutSeconds: number }
  s3: S3Config | null
  ssh: { dir: string; defaultKey: string | null }
  tools: Record<string, string>
}

export interface ConfigResponse {
  status: 'ok' | 'missing' | 'invalid'
  path: string
  examplePath: string
  error: string | null
  warnings: string[]
  /** Empty lists when the status is not ok. */
  config: AppConfig
}

// ---- jobs and streams: Features/Jobs/IJobService.cs, Core/Streams ----

export type RunState = 'queued' | 'running' | 'succeeded' | 'failed' | 'cancelled' | 'interrupted'

export const isFinished = (state: RunState) => state !== 'queued' && state !== 'running'

export interface JobInfo {
  /** Also the stream id of its output. */
  id: string
  kind: string
  title: string
  project: string | null
  commandLine: string
  state: RunState
  exitCode: number | null
  error: string | null
  createdAt: string
  startedAt: string | null
  endedAt: string | null
  meta: Record<string, string>
}

export interface TailInfo {
  /** Also the stream id of its output. */
  id: string
  title: string
  project: string | null
  commandLine: string
  state: RunState
  exitCode: number | null
  error: string | null
  startedAt: string
}

export interface StreamStatus {
  id: string
  kind: 'job' | 'tail'
  title: string
  commandLine: string
  state: RunState
  exitCode: number | null
  error: string | null
}

/** Text frames of WS /api/streams/{id}; binary frames are output. */
export type StreamMessage =
  | ({ type: 'info' | 'end' } & StreamStatus)
  | { type: 'skipped'; bytes: number }
  | { type: 'notFound' }

// ---- system: Features/SystemInfo ----

export interface SystemInfo {
  os: string
  dataDir: string
  /** The self test endpoints are available (development mode). */
  selfTest: boolean
}

export interface ToolInfo {
  name: string
  found: boolean
  path: string | null
  version: string | null
  purpose: string
  installHint: string
}
