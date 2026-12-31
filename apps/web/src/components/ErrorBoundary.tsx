import { Component, type ErrorInfo, type ReactNode } from "react";
import { DiagnosticNotice } from "./DiagnosticNotice";

interface State {
  diagnosticId: string | null;
}

/** Last-resort error boundary: fails closed and provides an actionable support identifier. */
export class ErrorBoundary extends Component<{ children: ReactNode }, State> {
  state: State = { diagnosticId: null };

  static getDerivedStateFromError(): State {
    return { diagnosticId: crypto.randomUUID() };
  }

  componentDidCatch(error: Error, info: ErrorInfo): void {
    // Clinical payloads are deliberately excluded from client diagnostic logs.
    console.error("RadPlan shell render failure", { diagnosticId: this.state.diagnosticId, error, info });
  }

  render(): ReactNode {
    if (this.state.diagnosticId) {
      return (
        <main className="fatal-error">
          <DiagnosticNotice
            title="The workspace could not be displayed"
            consequence="No clinical change was made."
            action="Reload the workspace. If the problem continues, contact support with the diagnostic identifier."
            traceId={this.state.diagnosticId}
          />
          <button type="button" onClick={() => window.location.reload()}>
            Reload workspace
          </button>
        </main>
      );
    }
    return this.props.children;
  }
}
