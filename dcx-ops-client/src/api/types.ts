// Twins of the backend's core types (Src/Core and the Jobs feature). A feature's own types live in its folder.
// Missing values arrive as null. Times are ISO strings in UTC.

// ---- used in several places of the config: Core/Config/ScheduleConfig.cs, NotificationsConfig.cs ----

export type Weekday = 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday' | 'sunday'

/** When something is done by itself. Times are "HH:mm" of this PC. Edit it with components/ScheduleEditor. */
export interface ScheduleConfig {
  kind: 'interval' | 'daily' | 'weekly'
  /** For an interval; hours and minutes are added. */
  hours?: number
  minutes?: number
  time?: string
  days?: Weekday[]
}

/** When the status checks lead to a message. */
export interface StatusRulesConfig {
  /** Failed checks in a row before something counts as down. */
  failures: number
  /** 0: no reminders. */
  reminderHours: number
  certificateDays: number[]
}

/** "notify" of anything that can send messages; null: off. Edit it with components/NotifyToggle. */
export interface NotifyConfig {
  enabled: boolean
  /** Names of channels; none: all that are on. */
  channels?: string[]
}

export interface NotificationChannelConfig {
  name: string
  type: 'telegram' | 'discord'
  enabled: boolean
  /** Masked. */
  botToken: string | null
  chatId: string | null
  /** Masked. */
  webhookUrl: string | null
}

// ---- config: Core/Config/AppConfig.cs; fields are documented there and in config/example.config.json ----

export type HostKind = 'local' | 'remote' | 'git'

export interface HostConfig {
  name: string
  kind: HostKind
  /** What this machine is, in a word of the user's own, e.g. "prod"; shown with nameWithLabel in features/ssh/names.ts. */
  label: string | null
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
  notify: NotifyConfig | null
}

// ---- projects: Core/Config/ProjectConfig.cs; dcx-ops-manager/docs/project-model.md ----

export interface LogSourceConfig {
  name: string
  type: 'docker' | 'file'
  /** For docker; null: the container of the service in this environment. */
  container: string | null
  /** For file; may hold * and ? and a date like %DATE% or %DATE:yyyy-MM-dd%. */
  path: string | null
  /** Only the most recently written of the files that match. */
  newestOnly: boolean
}

/** A message when a line of a log matches; edited with features/logs/alerts/AlertDialog. */
export interface LogAlertConfig {
  name: string
  enabled: boolean
  /** Null: all. */
  service: string | null
  environment: string | null
  /** Only with service and environment. */
  source: string | null
  pattern: string
  /** "pattern" and "ignore" are regular expressions, of .NET. */
  regex: boolean
  matchCase: boolean
  ignore: string | null
  count: number
  withinMinutes: number
  cooldownMinutes: number
  severity: 'problem' | 'info'
  notify: NotifyConfig | null
}

export interface ServiceEnvironmentConfig {
  /** Name of an environment of the project. */
  environment: string
  container: string | null
  ports: number[]
  logSources: LogSourceConfig[]
}

export interface ComposeConfig {
  files: string[]
  projectName: string | null
  service: string | null
  envFile: string | null
  profiles: string[]
  build: boolean
  workingDirectory: string | null
  /** Values are masked. */
  env: Record<string, string>
}

/** Either a program with arguments, or a line for bash. */
export interface CommandConfig {
  program: string | null
  args: string[]
  shell: string | null
  workingDirectory: string | null
  /** Values are masked. */
  env: Record<string, string>
}

export interface ServiceStartConfig {
  /** Id of a mode of the project. */
  mode: string
  kind: 'compose' | 'command'
  compose: ComposeConfig | null
  command: CommandConfig | null
  readyPort: number | null
  readySeconds: number
}

export interface ServiceStopConfig {
  kind: 'job' | 'composeStop' | 'composeDown' | 'command'
  compose: ComposeConfig | null
  command: CommandConfig | null
  freePorts: boolean
}

export interface ServiceConfig {
  name: string
  description: string | null
  environments: ServiceEnvironmentConfig[]
  start: ServiceStartConfig[]
  /** Null: end its job, or stop its container. */
  stop: ServiceStopConfig | null
  notify: NotifyConfig | null
}

export interface LauncherConfig {
  runArgs: string[]
  addArgs: string[]
  outputFolder: string
  files: string
  endLine: string | null
  windowsEndLine: string | null
  dropLines: string[]
  sharedService: string | null
  markerFiles: string[]
}

/** A way to start the project on this PC. */
export interface StartModeConfig {
  id: string
  name: string
  description: string | null
  runsIn: 'docker' | 'process'
  /** One script for all services; null: each service has its own start. */
  start: { kind: 'launcher' | 'script'; script: string; ownTerminal: boolean; omitArgs: string[]; launcher: LauncherConfig | null } | null
}

export interface ProjectStopConfig {
  kind: 'services' | 'script' | 'command'
  script: string | null
  command: CommandConfig | null
  freePorts: boolean
  note: string | null
}

export interface ScriptArgConfig {
  name: string
  label: string | null
  help: string | null
  type: 'text' | 'choice' | 'flag' | 'extra' | 'fixed' | 'number' | 'secret' | 'host' | 'hostLabel'
  format: string
  required: boolean
  default: string | null
  choices: string[]
  /** What the form shows for a choice, when that is not what is passed. */
  choiceLabels: Record<string, string>
  /** Of a choice, instead of "choices": the id of one of the lists of the project; see withLists in features/scripts/api.ts. */
  list: string | null
  /** Takes several values; in "default" and in what a form sends, each is on a line of its own. */
  multiple: boolean
  /** Between several values in one argument; null: the argument again for each. */
  separator: string | null
  min: number | null
  max: number | null
  /** Of a secret: the environment variable it is given as. */
  variable: string | null
  /** Of a secret: a text with line breaks, like a private key. */
  multiline: boolean
  /** Of a host: only hosts of these kinds; none: local and remote. */
  kinds: HostKind[]
  /** Of a hostLabel: the name of the argument of the type host whose machine is meant. */
  host: string | null
}

/** A dropdown that several scripts of a project use; edited in the file of the project. */
export interface ChoiceListConfig {
  /** Of an argument without a label of its own. */
  label: string | null
  choices: string[]
  choiceLabels: Record<string, string>
}

/** "onFailure": only when it did not go well. */
export type NotifyEnd = 'off' | 'on' | 'onFailure'

export interface ScriptConfig {
  id: string
  name: string
  description: string | null
  group: string | null
  /** Name of the service it is about. */
  service: string | null
  path: string
  windowsPath: string | null
  workingDirectory: string | null
  /** Null: this PC, unless there is an environment. */
  host: string | null
  /** Runs on the host of this environment. */
  environment: string | null
  runner: 'process' | 'screen'
  confirm: boolean
  /** For "screen": what "Notify me when it ends" is at first. */
  notifyEnd: NotifyEnd
  args: ScriptArgConfig[]
  /** Values are masked. */
  env: Record<string, string>
}

export interface ProjectConfig {
  id: string
  name: string
  description: string | null
  rootPath: string
  services: ServiceConfig[]
  modes: StartModeConfig[]
  stop: ProjectStopConfig | null
  /** By id. */
  lists: Record<string, ChoiceListConfig>
  scripts: ScriptConfig[]
  logAlerts: LogAlertConfig[]
  /** Names of mysqlTargets. */
  databases: string[]
  /** "local" is always there. */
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

export type EnvironmentKind = 'local' | 'development' | 'staging' | 'production' | 'other'

export interface EndpointConfig {
  name: string
  kind: 'http' | 'tcp'
  url: string | null
  address: string | null
  expectedStatus: number | null
  notify: NotifyConfig | null
  /** Before its certificate ends; null: as "notify". */
  certificateNotify: NotifyConfig | null
}

export interface EnvironmentConfig {
  name: string
  kind: EnvironmentKind
  /** Null: by the kind. */
  color: string | null
  /** Null: this PC for "local", else not known. */
  host: string | null
  description: string | null
  deployed: boolean
  endpoints: EndpointConfig[]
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
  notify: NotifyConfig | null
  /** Null: no schedule. */
  backup: BackupConfig | null
}

/** Core/Config/BackupConfig.cs. Edit it with features/mysql/backups/BackupDialog. */
export interface BackupConfig {
  enabled: boolean
  schedule: ScheduleConfig
  /** None: the target's own one. */
  databases?: string[]
  /** All on the server; databases does not count then. */
  allDatabases: boolean
  upload: boolean
  /** Also when it is uploaded. */
  keepLocal: boolean
  // A backup stays when any of these keeps it; without any, all stay.
  keepLast?: number
  keepDays?: number
  keepWeeks?: number
  keepMonths?: number
  /** The rules are also about dumps made by hand. */
  includeManual: boolean
  notify?: NotifyConfig
  notifySuccess: boolean
  /** None: 3. */
  notifyAfterSkips?: number
  /** None: twice the time between two runs. */
  overdueHours?: number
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
  notify: NotifyConfig | null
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
  /** Null: nothing was set up yet. */
  notifications: { channels: NotificationChannelConfig[]; status: StatusRulesConfig } | null
  statusChecks: { schedule: ScheduleConfig }
  jobHistory: { days: number; maxJobs: number; maxMegabytes: number }
  ssh: { dir: string; defaultKey: string | null }
  tools: Record<string, string>
}

/** Where the definition of a project is. */
export interface ProjectFile {
  id: string
  location: 'config' | 'repository'
  file: string | null
  path: string
  state: 'ok' | 'copy' | 'missing' | 'invalid'
  error: string | null
}

export interface ConfigResponse {
  status: 'ok' | 'missing' | 'invalid'
  path: string
  examplePath: string
  error: string | null
  warnings: string[]
  /** Empty lists when the status is not ok. */
  config: AppConfig
  /** Also those whose definition cannot be read; these are not in config.projects. */
  projectFiles: ProjectFile[]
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
