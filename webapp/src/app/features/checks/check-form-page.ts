import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ChecksApi } from '../../core/api/checks-api';
import { describeError } from '../../core/api/describe-error';
import { CheckInput } from '../../core/api/models';
import { WorkspaceAccess } from '../../core/api/workspace-access';
import { ChecksStore } from '../../core/state/checks.store';

/** Matches the server's limits (Check.MinInterval and friends), so most mistakes are caught before a round trip. */
export const INTERVAL_OPTIONS = [
  { seconds: 30, label: 'Every 30 seconds' },
  { seconds: 60, label: 'Every minute' },
  { seconds: 300, label: 'Every 5 minutes' },
  { seconds: 900, label: 'Every 15 minutes' },
  { seconds: 1800, label: 'Every 30 minutes' },
  { seconds: 3600, label: 'Every hour' },
] as const;

const GITHUB_MIN_INTERVAL_SECONDS = 60;
const WEBSITE_ADDRESS_MAX_LENGTH = 2048;

function parseWebsiteAddress(value: string, requirePublicWebsite: boolean): string | null {
  const address = value.trim();
  const hasWebScheme = /^https?:\/\//i.test(address);
  if (!address || /[\s\\]/u.test(address)) {
    return null;
  }

  // A colon may introduce a port in a bare address, or an unsupported scheme.
  if (!hasWebScheme && /^[a-z][a-z\d+.-]*:/i.test(address) && !/^[^:/?#]+:\d+(?:[/?#]|$)/.test(address)) {
    return null;
  }

  const absolute = hasWebScheme ? address : `https://${address}`;
  if (!/^https?:\/\/[^/?#]/i.test(absolute)) {
    return null;
  }

  let url: URL;
  try {
    url = new URL(absolute);
  } catch {
    return null;
  }
  if (url.href.length > WEBSITE_ADDRESS_MAX_LENGTH) {
    return null;
  }

  if (requirePublicWebsite) {
    const host = url.hostname.replace(/\.$/, '');
    const labels = host.split('.');
    if (
      url.port || url.username || url.password ||
      host.length > 253 || labels.length < 2 || /^(?:\d+\.){3}\d+$/.test(host) ||
      labels.some((label) => label.length > 63 || !/^[a-z\d](?:[a-z\d-]*[a-z\d])?$/i.test(label))
    ) {
      return null;
    }
  } else if (!hasWebScheme && (url.username || url.password)) {
    return null;
  }

  return url.href;
}

@Component({
  selector: 'app-check-form-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './check-form-page.html',
  styleUrl: './check-form-page.scss',
})
export class CheckFormPage implements OnInit {
  private readonly api = inject(ChecksApi);
  private readonly store = inject(ChecksStore);
  private readonly router = inject(Router);
  protected readonly access = inject(WorkspaceAccess);

  /** Route parameter, bound by withComponentInputBinding. Absent when creating. */
  readonly id = input<string>();

  protected readonly intervals = computed(() =>
    this.access.githubSignInEnabled()
      ? INTERVAL_OPTIONS.filter((option) => option.seconds >= GITHUB_MIN_INTERVAL_SECONDS)
      : INTERVAL_OPTIONS,
  );
  protected readonly saving = signal(false);
  protected readonly loading = signal(false);
  protected readonly serverError = signal<string | null>(null);

  protected readonly form = new FormGroup({
    name: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(100)] }),
    url: new FormControl('', {
      nonNullable: true,
      validators: (control) =>
        parseWebsiteAddress(control.value, this.access.githubSignInEnabled()) ? null : { websiteAddress: true },
    }),
    intervalSeconds: new FormControl(60, { nonNullable: true, validators: [Validators.required] }),
    failureThreshold: new FormControl(3, {
      nonNullable: true,
      validators: [Validators.required, Validators.min(1), Validators.max(10)],
    }),
  });

  async ngOnInit(): Promise<void> {
    const id = this.id();
    if (!id) {
      return;
    }

    this.loading.set(true);
    try {
      const check = this.store.find(id) ?? (await firstValueFrom(this.api.get(id)));
      this.form.setValue({
        name: check.name,
        url: check.url,
        intervalSeconds: this.access.githubSignInEnabled()
          ? Math.max(check.intervalSeconds, GITHUB_MIN_INTERVAL_SECONDS)
          : check.intervalSeconds,
        failureThreshold: check.failureThreshold,
      });
    } catch (error) {
      this.serverError.set(describeError(error));
    } finally {
      this.loading.set(false);
    }
  }

  protected showError(control: keyof typeof this.form.controls): boolean {
    const field = this.form.controls[control];
    return field.invalid && (field.touched || field.dirty);
  }

  protected async save(): Promise<void> {
    if (!this.access.canManage() || this.saving()) {
      return;
    }
    const raw = this.form.getRawValue();
    const url = parseWebsiteAddress(raw.url, this.access.githubSignInEnabled());
    if (this.form.invalid || url === null) {
      this.form.markAllAsTouched();
      return;
    }

    const input: CheckInput = { ...raw, url };
    this.form.controls.url.setValue(url);
    const id = this.id();

    this.saving.set(true);
    this.serverError.set(null);
    try {
      const saved = id ? await this.store.update(id, input) : await this.store.create(input);
      await this.router.navigate(['/checks', saved.id]);
    } catch (error) {
      this.serverError.set(describeError(error));
    } finally {
      this.saving.set(false);
    }
  }
}
