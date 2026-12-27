import { Anchor, Text, UnstyledButton } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { Problem, StatusEntry } from './api'
import { explanations, nextStep } from './problems'

interface StatusReasonProps {
  message: string
  problem?: Problem | null
  /** For the link to where it is solved. */
  item?: StatusEntry['item']
  /** URL of the Databases page to stay on. */
  databases?: string
  color?: string
  size?: string
  /** More buttons after the link. */
  children?: ReactNode
}

/** Why something does not work: one line, the next step as a link, and what it means behind a click. */
export function StatusReason({ message, problem, item, databases, color, size = 'sm', children }: StatusReasonProps) {
  const [open, setOpen] = useState(false)
  const step = problem && item && nextStep(problem, item, databases)
  const explanation = problem && explanations[problem]
  return (
    <div>
      <Text fz={size} c={color} style={{ overflowWrap: 'anywhere' }}>
        {message}
      </Text>
      {(step || explanation || children) && (
        <div className="status-reason-actions">
          {step && (
            <Anchor component={Link} to={step.to} fz="xs" fw={600}>
              {step.label}
            </Anchor>
          )}
          {children}
          {explanation && (
            <UnstyledButton className="status-reason-more" aria-expanded={open} onClick={() => setOpen(!open)}>
              What does this mean?
            </UnstyledButton>
          )}
        </div>
      )}
      {open && explanation && (
        <Text fz="xs" c="dimmed" maw={640} mt={2}>
          {explanation}
        </Text>
      )}
    </div>
  )
}
