import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ChecksApi } from '../../core/api/checks-api';
import { WorkspaceAccess } from '../../core/api/workspace-access';
import { ChecksStore } from '../../core/state/checks.store';
import { CheckFormPage } from './check-form-page';

describe('The signed-in check form', () => {
  let create: ReturnType<typeof vi.fn>;
  let find: ReturnType<typeof vi.fn>;
  let update: ReturnType<typeof vi.fn>;
  let githubSignInEnabled: boolean;

  beforeEach(async () => {
    create = vi.fn();
    find = vi.fn();
    update = vi.fn();
    githubSignInEnabled = true;
    await TestBed.configureTestingModule({
      imports: [CheckFormPage],
      providers: [
        provideRouter([]),
        { provide: ChecksApi, useValue: {} },
        { provide: ChecksStore, useValue: { create, find, update } },
        {
          provide: WorkspaceAccess,
          useValue: {
            canManage: () => true,
            loading: () => false,
            unavailable: () => false,
            githubSignInEnabled: () => githubSignInEnabled,
          },
        },
      ],
    }).compileComponents();
  });

  async function render(id?: string): Promise<{ fixture: ComponentFixture<CheckFormPage>; element: HTMLElement }> {
    const fixture = TestBed.createComponent(CheckFormPage);
    if (id) {
      fixture.componentRef.setInput('id', id);
    }
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    if (!id) {
      fillInput(element, 'name', 'Status page');
      fillInput(element, 'url', 'https://status.example.org/health');
    }
    return { fixture, element };
  }

  function fillInput(element: HTMLElement, id: string, value: string): void {
    const field = element.querySelector<HTMLInputElement>(`#${id}`)!;
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
  }

  async function submit(fixture: ComponentFixture<CheckFormPage>, element: HTMLElement): Promise<void> {
    element.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
  }

  it.each([
    ['example.org', 'https://example.org/'],
    ['  example.org:443/health?region=west  ', 'https://example.org/health?region=west'],
    ['http://status.example.org/health', 'http://status.example.org/health'],
  ])('saves the address %s and opens the check', async (value, url) => {
    create.mockResolvedValueOnce({ id: 'new-check' });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const { fixture, element } = await render();
    fillInput(element, 'url', value);

    expect(element.querySelector('#check-url-help')?.textContent).toContain('PulseBoard adds HTTPS');
    await submit(fixture, element);

    expect(create).toHaveBeenCalledExactlyOnceWith({
      name: 'Status page',
      url,
      intervalSeconds: 60,
      failureThreshold: 3,
    });
    expect(navigate).toHaveBeenCalledWith(['/checks', 'new-check']);
  });

  it.each([
    '',
    'two words',
    'https:///example.org',
    'ftp://example.org',
    'bad..example.org',
    'https://user@example.org',
    'example.org:8080',
  ])('asks the user to double-check unsupported addresses such as %j', async (value) => {
    const { fixture, element } = await render();
    fillInput(element, 'url', value);
    await submit(fixture, element);

    const url = element.querySelector<HTMLInputElement>('#url');
    expect(create).not.toHaveBeenCalled();
    expect(url?.value).toBe(value);
    expect(url?.getAttribute('aria-invalid')).toBe('true');
    expect(url?.getAttribute('aria-describedby')).toContain('check-url-error');
    expect(element.querySelector('#check-url-error')?.textContent).toContain('Double-check the website address.');
  });

  it('normalizes the URL when editing an existing check', async () => {
    find.mockReturnValue({
      id: 'existing-check',
      name: 'Existing page',
      url: 'https://example.org/',
      intervalSeconds: 300,
      failureThreshold: 4,
    });
    update.mockResolvedValueOnce({ id: 'existing-check' });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const { fixture, element } = await render('existing-check');
    fillInput(element, 'url', 'example.org/ready');
    await submit(fixture, element);

    expect(update).toHaveBeenCalledExactlyOnceWith('existing-check', {
      name: 'Existing page',
      url: 'https://example.org/ready',
      intervalSeconds: 300,
      failureThreshold: 4,
    });
  });

  it('keeps local addresses and custom ports available in a local workspace', async () => {
    githubSignInEnabled = false;
    create.mockResolvedValueOnce({ id: 'local-check' });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const { fixture, element } = await render();
    fillInput(element, 'url', 'http://localhost:8080/status');
    await submit(fixture, element);

    expect(create).toHaveBeenCalledExactlyOnceWith({
      name: 'Status page',
      url: 'http://localhost:8080/status',
      intervalSeconds: 60,
      failureThreshold: 3,
    });
  });

  it('shows validation errors without clearing the form', async () => {
    const detail = 'Use a public HTTP or HTTPS URL on the standard port.';
    create.mockRejectedValueOnce(new HttpErrorResponse({
      status: 400,
      error: { detail },
    }));
    const { fixture, element } = await render();
    await submit(fixture, element);

    expect(element.querySelector('.check-error')?.textContent).toBe(detail);
    expect(element.querySelector<HTMLInputElement>('#name')?.value).toBe('Status page');
    expect(element.querySelector<HTMLInputElement>('#url')?.value).toBe('https://status.example.org/health');
    expect(element.querySelector('button[type="submit"]')?.textContent).toContain('Add check');
  });
});
