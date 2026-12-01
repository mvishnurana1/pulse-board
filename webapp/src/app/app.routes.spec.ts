import { provideHttpClient } from '@angular/common/http';
import { WritableSignal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from './app.routes';
import { WorkspaceAccess } from './core/api/workspace-access';
import { ChecksStore } from './core/state/checks.store';
import { CheckFormPage } from './features/checks/check-form-page';
import { ChecksPage } from './features/checks/checks-page';
import { LoginPage } from './features/login/login-page';

describe('Check management routes', () => {
  let canManage: WritableSignal<boolean>;

  beforeEach(() => {
    canManage = signal(false);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideRouter(routes),
        {
          provide: WorkspaceAccess,
          useValue: {
            canManage,
            isPublic: () => !canManage(),
            githubSignInEnabled: () => false,
            loading: () => false,
            unavailable: () => false,
            resolved: Promise.resolve(),
          },
        },
        {
          provide: ChecksStore,
          useValue: {
            checks: () => [],
            summary: () => ({ total: 0, up: 0, down: 0, paused: 0, pending: 0, averageResponseMs: null }),
            ensureLoaded: async () => {},
            error: () => null,
            loading: () => false,
          },
        },
      ],
    });
  });

  it('links public visitors to sign-in when they want to add checks', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/', ChecksPage);

    const addChecks = harness.routeNativeElement?.querySelector<HTMLAnchorElement>('a.button--primary');
    expect(addChecks?.textContent).toBe('Add more checks');
    expect(addChecks?.getAttribute('href')).toBe('/login');
  });

  it.each(['/checks/new', '/checks/moodflicks/edit'])('redirects public visitors from %s to sign-in', async (url) => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, LoginPage);

    expect(harness.routeNativeElement?.textContent).toContain('Continue with GitHub');
  });

  it('keeps the check creation form available in the management workspace', async () => {
    canManage.set(true);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/checks/new', CheckFormPage);

    expect(harness.routeNativeElement?.querySelector('input#url[inputmode="url"]')).not.toBeNull();
  });
});
