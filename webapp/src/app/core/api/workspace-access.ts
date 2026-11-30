import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ClockService } from '../../shared/clock.service';
import { appUrl } from './app-url';

interface WorkspaceSettings {
  enabled: boolean;
  githubSignInEnabled: boolean;
}

@Injectable({ providedIn: 'root' })
export class WorkspaceAccess {
  private readonly clock = inject(ClockService);
  private readonly requestStartedAt = Date.now();
  private readonly serverOffsetMs = signal(0);
  private readonly settings = signal<WorkspaceSettings | null | undefined>(undefined);
  readonly resolved = firstValueFrom(
    inject(HttpClient).get<WorkspaceSettings>(appUrl('api/workspace'), { observe: 'response' }),
  )
    .then(({ body: settings, headers }) => {
      const serverTime = Date.parse(headers.get('Date') ?? '');
      if (Number.isFinite(serverTime)) {
        // Estimate the server clock at the midpoint of the request.
        this.serverOffsetMs.set(serverTime - (this.requestStartedAt + Date.now()) / 2);
      }
      this.settings.set(settings);
      return settings;
    })
    .catch(() => {
      this.settings.set(null);
      return null;
    });

  readonly isPublic = computed(() => this.settings()?.enabled === true);
  readonly canManage = computed(() => this.settings()?.enabled === false);
  readonly loading = computed(() => this.settings() === undefined);
  readonly unavailable = computed(() => this.settings() === null);
  readonly githubSignInEnabled = computed(() => this.settings()?.githubSignInEnabled === true);
  readonly now = computed(() => this.clock.now() + this.serverOffsetMs());
}
