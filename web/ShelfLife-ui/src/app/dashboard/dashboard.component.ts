import { Component, inject, signal, OnInit } from '@angular/core';
import { DatePipe, formatDate } from '@angular/common';
import { RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { AuthService } from '../shared/services/auth.service';
import { InsightsService } from '../insights/insights.service';
import { LendingService } from '../lending/lending.service';
import { IdentityService } from '../identity/identity.service';
import { MyLoanDto, MyHoldDto } from '../shared/models/lending.models';

type CardStatus = 'loading' | 'loaded' | 'no-api' | 'role-restricted' | 'error';

interface MetricCard {
  title: string;
  icon: string;
  iconBg: string;
  /** Numeric metric (counts). */
  value: number | null;
  /** Non-numeric metric (e.g. a date). Rendered instead of `value` when set. */
  valueText?: string | null;
  status: CardStatus;
  subtitle: string;
  route?: string;
}

// Rows fetched per widget group — capped at the API's max page size (100).
const MAX_PAGE = 100;

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [
    DatePipe,
    RouterLink,
    MatCardModule,
    MatIconModule,
    MatButtonModule,
  ],
  templateUrl: './dashboard.component.html',
})
export class DashboardComponent implements OnInit {
  readonly auth = inject(AuthService);
  private readonly insights = inject(InsightsService);
  private readonly lending = inject(LendingService);
  private readonly identity = inject(IdentityService);
  readonly today = new Date();

  readonly cards = signal<MetricCard[]>([]);

  ngOnInit(): void {
    if (this.auth.isLibrarian()) {
      this.initLibrarianCards();
    } else {
      this.initMemberCards();
    }
  }

  private initLibrarianCards(): void {
    this.cards.set([
      { title: 'Overdue Loans',  icon: 'warning_amber', iconBg: '#e53935', value: null, status: 'loading', subtitle: 'Total overdue',        route: '/insights/overdue' },
      { title: 'Popular Titles', icon: 'trending_up',   iconBg: '#3f51b5', value: null, status: 'loading', subtitle: 'Tracked titles',        route: '/insights/popular' },
      { title: 'Active Loans',   icon: 'menu_book',     iconBg: '#43a047', value: null, status: 'loading', subtitle: 'Currently checked out', route: '/lending/loans'    },
      { title: 'Members',        icon: 'people',        iconBg: '#fb8c00', value: null, status: 'loading', subtitle: 'Registered members',    route: '/identity/members' },
    ]);

    this.insights.getOverdueLoans(1, 1).subscribe({
      next: r => this.patchCard(0, { value: r.totalCount, status: 'loaded' }),
      error: () => this.patchCard(0, { status: 'error' }),
    });

    this.insights.getPopularTitles(1, 1).subscribe({
      next: r => this.patchCard(1, { value: r.totalCount, status: 'loaded' }),
      error: () => this.patchCard(1, { status: 'error' }),
    });

    this.lending.getLoans(1, 1, true).subscribe({
      next: r => this.patchCard(2, { value: r.totalCount, status: 'loaded' }),
      error: () => this.patchCard(2, { status: 'error' }),
    });

    this.identity.getMembers(1, 1).subscribe({
      next: r => this.patchCard(3, { value: r.totalCount, status: 'loaded' }),
      error: () => this.patchCard(3, { status: 'error' }),
    });
  }

  private initMemberCards(): void {
    const thisMonth = formatDate(this.today, 'MMMM', 'en-US');

    this.cards.set([
      { title: 'Active Loans',        icon: 'menu_book',            iconBg: '#1565c0', value: null,                status: 'loading', subtitle: 'Currently borrowed',     route: '/lending/my-loans' },
      { title: 'Active Holds',        icon: 'bookmark',             iconBg: '#6a1b9a', value: null,                status: 'loading', subtitle: 'Books in your queue',    route: '/lending/my-holds' },
      { title: 'Ready for Pickup',    icon: 'notifications_active', iconBg: '#2e7d32', value: null,                status: 'loading', subtitle: 'Holds ready to collect', route: '/lending/my-holds' },
      { title: 'Next Due Date',       icon: 'event',                iconBg: '#ef6c00', value: null, valueText: null, status: 'loading', subtitle: 'Earliest active loan',   route: '/lending/my-loans' },
      { title: 'Borrowed This Month', icon: 'auto_stories',         iconBg: '#00838f', value: null,                status: 'loading', subtitle: thisMonth,               route: '/lending/my-loans' },
    ]);

    // Active loans → "Active Loans" count + "Next Due Date" (earliest due date).
    this.lending.getMyLoans(1, MAX_PAGE, true).subscribe({
      next: r => {
        this.patchCard(0, { value: r.totalCount, status: 'loaded' });
        this.patchCard(3, { valueText: this.earliestDueDate(r.items), status: 'loaded' });
      },
      error: () => {
        this.patchCard(0, { status: 'error' });
        this.patchCard(3, { status: 'error' });
      },
    });

    // Holds → "Active Holds" count + "Ready for Pickup" (holds already marked ready).
    this.lending.getMyHolds(1, MAX_PAGE).subscribe({
      next: r => {
        this.patchCard(1, { value: r.totalCount, status: 'loaded' });
        this.patchCard(2, { value: this.countReady(r.items), status: 'loaded' });
      },
      error: () => {
        this.patchCard(1, { status: 'error' });
        this.patchCard(2, { status: 'error' });
      },
    });

    // All loans → "Borrowed This Month" (rows are ordered newest-first, so page 1 covers it).
    this.lending.getMyLoans(1, MAX_PAGE, false).subscribe({
      next: r => this.patchCard(4, { value: this.countBorrowedThisMonth(r.items), status: 'loaded' }),
      error: () => this.patchCard(4, { status: 'error' }),
    });
  }

  // ── Derivations (pure, from data the frontend already fetches) ──────────────

  private earliestDueDate(loans: MyLoanDto[]): string {
    const times = loans
      .map(l => new Date(l.dueDate).getTime())
      .filter(t => !Number.isNaN(t));
    if (times.length === 0) return '—';
    return formatDate(new Date(Math.min(...times)), 'MMM d', 'en-US');
  }

  private countReady(holds: MyHoldDto[]): number {
    return holds.filter(h => (h.status ?? '').toLowerCase() === 'ready').length;
  }

  private countBorrowedThisMonth(loans: MyLoanDto[]): number {
    const m = this.today.getMonth();
    const y = this.today.getFullYear();
    return loans.filter(l => {
      const d = new Date(l.borrowedAt);
      return !Number.isNaN(d.getTime()) && d.getMonth() === m && d.getFullYear() === y;
    }).length;
  }

  private patchCard(idx: number, changes: Partial<MetricCard>): void {
    this.cards.update(cs => {
      const updated = [...cs];
      updated[idx] = { ...updated[idx], ...changes };
      return updated;
    });
  }
}
