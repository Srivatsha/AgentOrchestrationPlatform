/**
 * File: ErrorBoundary.tsx
 * Stops one crashed page from blanking the whole Console. React unmounts the entire tree on an
 * uncaught render error, so without this a single bad value takes the navigation down with it and
 * leaves a white screen with no explanation. A class because React offers no hook for this.
 */
import { Component, type ErrorInfo, type ReactNode } from 'react';

/** Props for {@link ErrorBoundary}. */
export interface ErrorBoundaryProps {
  /** Names what failed, in the message shown to the person. */
  readonly title: string;
  readonly children: ReactNode;
}

/** Shows a recoverable message in place of a subtree that crashed while rendering. */
export class ErrorBoundary extends Component<ErrorBoundaryProps, { error: Error | null }> {
  /** Starts with nothing wrong. */
  override state = { error: null as Error | null };

  /** Switches to the fallback on the render after a crash. */
  static getDerivedStateFromError(error: Error) {
    return { error };
  }

  /** Records the crash for whoever is looking at the browser console; there is no client log sink. */
  override componentDidCatch(error: Error, info: ErrorInfo) {
    console.error(`${this.props.title} crashed`, error, info.componentStack);
  }

  /** Renders the children, or the fallback once they have crashed. */
  override render() {
    if (!this.state.error) {
      return this.props.children;
    }

    return (
      <div role="alert" className="m-4 rounded-md border border-danger bg-surface p-4">
        <p className="text-sm font-semibold text-ink">{this.props.title} hit a problem and stopped.</p>
        <p className="mt-1 text-sm text-ink-soft">Your last saved version is safe. Edits from the last few seconds may not have been saved.</p>
        <button type="button" className="btn-secondary mt-3" onClick={() => window.location.reload()}>
          Reload
        </button>
      </div>
    );
  }
}
