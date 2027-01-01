import { Route, Routes } from "react-router-dom";
import { AppShell } from "./AppShell";
import { WorkspacePage } from "../pages/WorkspacePage";
import { TaskPage } from "../pages/TaskPage";
import { PatientsPage } from "../pages/PatientsPage";
import { ObjectRoutePage } from "../pages/ObjectRoutePage";
import { MultiViewWorkspacePage } from "../pages/MultiViewWorkspacePage";
import { ConnectPage } from "../pages/ConnectPage";
import { RequireWorkspace } from "../connection/RequireWorkspace";
import { WorkspaceNavigationProvider } from "../workspace/WorkspaceNavigationContext";

export function App() {
  return (
    <Routes>
      <Route path="connect" element={<ConnectPage />} />
      <Route
        element={
          <RequireWorkspace>
            <WorkspaceNavigationProvider>
              <AppShell />
            </WorkspaceNavigationProvider>
          </RequireWorkspace>
        }
      >
        <Route index element={<WorkspacePage />} />
        <Route path="patients" element={<PatientsPage />} />
        <Route path="patients/:patientId/objects/:objectId" element={<ObjectRoutePage />} />
        <Route path="patients/:patientId/objects/:objectId/revisions/:revisionId" element={<ObjectRoutePage />} />
        <Route path="patients/:patientId/workspace" element={<MultiViewWorkspacePage />} />
        <Route path="contour" element={<TaskPage titleKey="contour.title" bodyKey="contour.body" />} />
        <Route path="plan" element={<TaskPage titleKey="plan.title" bodyKey="plan.body" />} />
        <Route path="review" element={<TaskPage titleKey="review.title" bodyKey="review.body" />} />
        <Route path="settings" element={<TaskPage titleKey="settings.title" bodyKey="settings.body" />} />
        <Route path="*" element={<TaskPage titleKey="error.title" bodyKey="error.action" />} />
      </Route>
    </Routes>
  );
}
