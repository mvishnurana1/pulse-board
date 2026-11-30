import { DOCUMENT } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { appUrl } from './app-url';

describe('appUrl', () => {
  it('keeps the admin route prefix for the API and live connection on deep links', () => {
    TestBed.configureTestingModule({
      providers: [
        { provide: DOCUMENT, useValue: { baseURI: 'https://pulseboard.example/admin/' } },
      ],
    });

    TestBed.runInInjectionContext(() => {
      expect(appUrl('api/checks')).toBe('/admin/api/checks');
      expect(appUrl('hubs/checks')).toBe('/admin/hubs/checks');
    });
  });
});
