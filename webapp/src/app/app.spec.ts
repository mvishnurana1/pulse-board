import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject } from 'rxjs';
import { App } from './app';
import { RealtimeService } from './core/realtime/realtime.service';

class FakeRealtimeService {
  readonly status = signal<'connected'>('connected');
  readonly resultRecorded = new Subject();
  readonly wentDown = new Subject();
  readonly recovered = new Subject();
  start = vi.fn().mockResolvedValue(undefined);
}

@Component({ template: '' })
class LoginStub {}

describe('App shell', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([{ path: 'login', component: LoginStub }]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: RealtimeService, useClass: FakeRealtimeService },
      ],
    }).compileComponents();
  });

  it('starts the live connection', () => {
    TestBed.createComponent(App);
    const realtime = TestBed.inject(RealtimeService) as unknown as FakeRealtimeService;
    expect(realtime.start).toHaveBeenCalled();
  });

  it('renders navigation and the live indicator', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('.brand')?.textContent).toContain('PulseBoard');
    expect(element.querySelectorAll('.nav__link').length).toBe(2);
    expect(element.querySelector('.connection')?.textContent).toContain('Live');
  });

  it('links to the sign-in page from the public dashboard', async () => {
    const fixture = TestBed.createComponent(App);
    TestBed.inject(HttpTestingController).expectOne('/api/workspace').flush({
      enabled: true,
      githubSignInEnabled: false,
    });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('a[href="/login"]')?.textContent).toContain('Sign in');
  });

  it('keeps the native sign-out form in the authenticated workspace', async () => {
    const fixture = TestBed.createComponent(App);
    TestBed.inject(HttpTestingController).expectOne('/api/workspace').flush({
      enabled: false,
      githubSignInEnabled: true,
    });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('form[method="post"][action="/auth/logout"]')?.textContent)
      .toContain('Sign out');
    expect(element.querySelector('a[href="/login"]')).toBeNull();
  });

  it('hides the dashboard shell on the landing page even with a sign-in status query', async () => {
    const fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl('/login?signin=unavailable');
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelector('.topbar')).toBeNull();
    expect(element.querySelector('main.container')).toBeNull();
  });
});
