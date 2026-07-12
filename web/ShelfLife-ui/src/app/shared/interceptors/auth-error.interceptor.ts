import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../services/auth.service';

/**
 * Handles authentication failures globally. When a protected API call returns 401
 * (expired or invalid token), clear the session and send the user to the login page
 * so they aren't left stuck behind generic errors.
 *
 * The login/register endpoints are skipped so a bad-credentials 401 is surfaced by
 * those forms themselves rather than triggering a redirect.
 */
export const authErrorInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  return next(req).pipe(
    catchError((error: HttpErrorResponse) => {
      const isAuthEndpoint =
        req.url.includes('/identity/login') || req.url.includes('/identity/register');

      if (error.status === 401 && !isAuthEndpoint) {
        auth.logout();
        router.navigate(['/login']);
      }

      return throwError(() => error);
    })
  );
};
