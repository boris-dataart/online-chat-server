import { Navigate, Route, Routes } from 'react-router';
import { AuthProvider } from '../auth/AuthProvider';
import { RequireAnonymous, RequireAuth } from '../auth/RouteGuards';
import { ForgotPasswordPage } from '../features/auth/ForgotPasswordPage';
import { RegisterPage } from '../features/auth/RegisterPage';
import { ResetPasswordPage } from '../features/auth/ResetPasswordPage';
import { SignInPage } from '../features/auth/SignInPage';
import { SessionsPage } from '../features/sessions/SessionsPage';
import { RealtimeProvider } from '../realtime/RealtimeProvider';
import type { HubConnectionLike } from '../realtime/hubClient';
import { ChatHome } from '../shell/ChatHome';
import { AppShell, PublicLayout } from '../shell/Layouts';

export function AppRoutes() {
  return (
    <Routes>
      <Route element={<PublicLayout />}>
        <Route element={<RequireAnonymous />}>
          <Route path="/sign-in" element={<SignInPage />} />
          <Route path="/register" element={<RegisterPage />} />
        </Route>
        {/* Reachable signed in or not: the reset link arrives by email and works in any browser. */}
        <Route path="/forgot-password" element={<ForgotPasswordPage />} />
        <Route path="/reset-password" element={<ResetPasswordPage />} />
      </Route>
      <Route element={<RequireAuth />}>
        <Route element={<AppShell />}>
          <Route index element={<ChatHome />} />
          <Route path="/sessions" element={<SessionsPage />} />
        </Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

interface AppProps {
  createConnection?: () => HubConnectionLike;
}

/** Providers around the routes. The router and the API client are supplied by the caller. */
export function App({ createConnection }: AppProps) {
  return (
    <AuthProvider>
      <RealtimeProvider {...(createConnection ? { createConnection } : {})}>
        <AppRoutes />
      </RealtimeProvider>
    </AuthProvider>
  );
}
