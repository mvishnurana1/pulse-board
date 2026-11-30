import { inject } from '@angular/core';
import { CanActivateFn, Router, Routes } from '@angular/router';
import { WorkspaceAccess } from './core/api/workspace-access';

const requireWorkspace: CanActivateFn = async () => {
  const access = inject(WorkspaceAccess);
  const router = inject(Router);
  await access.resolved;
  return access.canManage() || router.createUrlTree(['/login']);
};

// Each page is lazy-loaded, so the first load only ships the shell and the requested page.
export const routes: Routes = [
  {
    path: 'login',
    title: 'Sign in · PulseBoard',
    loadComponent: () => import('./features/login/login-page').then((m) => m.LoginPage),
  },
  {
    path: 'auth/github',
    pathMatch: 'full',
    redirectTo: '/login?signin=unavailable',
  },
  {
    path: '',
    title: 'Checks · PulseBoard',
    loadComponent: () => import('./features/checks/checks-page').then((m) => m.ChecksPage),
  },
  {
    path: 'checks/new',
    title: 'Add check · PulseBoard',
    canActivate: [requireWorkspace],
    loadComponent: () => import('./features/checks/check-form-page').then((m) => m.CheckFormPage),
  },
  {
    path: 'checks/:id',
    title: 'Check · PulseBoard',
    loadComponent: () => import('./features/checks/check-detail-page').then((m) => m.CheckDetailPage),
  },
  {
    path: 'checks/:id/edit',
    title: 'Edit check · PulseBoard',
    canActivate: [requireWorkspace],
    loadComponent: () => import('./features/checks/check-form-page').then((m) => m.CheckFormPage),
  },
  {
    path: 'incidents',
    title: 'Incidents · PulseBoard',
    loadComponent: () => import('./features/incidents/incidents-page').then((m) => m.IncidentsPage),
  },
  { path: '**', redirectTo: '' },
];
