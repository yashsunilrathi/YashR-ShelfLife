import { Component, ViewChild, computed, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet, NavigationEnd } from '@angular/router';
import { MatSidenav, MatSidenavModule } from '@angular/material/sidenav';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatListModule } from '@angular/material/list';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatDividerModule } from '@angular/material/divider';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatMenuModule } from '@angular/material/menu';
import { BreakpointObserver } from '@angular/cdk/layout';
import { toSignal, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { map, filter } from 'rxjs';
import { AuthService } from '../../shared/services/auth.service';

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [
    RouterOutlet, RouterLink, RouterLinkActive,
    MatSidenavModule, MatToolbarModule, MatListModule,
    MatIconModule, MatButtonModule, MatDividerModule, MatTooltipModule, MatMenuModule,
  ],
  templateUrl: './shell.component.html',
})
export class ShellComponent {
  @ViewChild('sidenav') private readonly sidenav!: MatSidenav;

  readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly bp = inject(BreakpointObserver);

  readonly isHandset = toSignal(
    this.bp.observe('(max-width: 768px)').pipe(map(r => r.matches)),
    { initialValue: false }
  );

  /** Desktop-only rail collapse. Ignored on handset (sidenav is an overlay there). */
  readonly collapsed = signal(false);

  /** True only when the sidebar is showing as a collapsed icon rail (desktop + collapsed). */
  readonly railCollapsed = computed(() => this.collapsed() && !this.isHandset());

  constructor() {
    // Close sidenav automatically after navigation on mobile
    this.router.events.pipe(
      filter(e => e instanceof NavigationEnd),
      takeUntilDestroyed()
    ).subscribe(() => {
      if (this.isHandset()) this.sidenav?.close();
    });
  }

  toggleSidenav(): void {
    this.sidenav.toggle();
  }

  toggleCollapsed(): void {
    this.collapsed.update(c => !c);
  }

  /** Global search — routes to the existing catalog search, forwarding the term (no new API). */
  search(term: string): void {
    const q = term.trim();
    this.router.navigate(['/catalog/search'], q ? { queryParams: { search: q } } : {});
  }

  logout(): void {
    this.auth.logout();
    this.router.navigate(['/login']);
  }
}
