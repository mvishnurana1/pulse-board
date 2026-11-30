import { DOCUMENT } from '@angular/common';
import { inject } from '@angular/core';

/** Uses the SPA's base href for root and nested deployments. */
export function appUrl(path: string): string {
  return new URL(path, inject(DOCUMENT).baseURI).pathname;
}
