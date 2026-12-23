import { Component, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';

interface SocialAccount { id: string; platform: string; name: string; handle: string; profileImage: string; followers: number | null; status: string; mode: string }
interface ContentItem { id: string; accountId: string; platform: string; title: string; format: string; thumbnail: string; publishedAt: string; views: number | null; likes: number | null; comments: number | null; reach: number | null; engagementRate: number | null }

@Component({ selector: 'app-root', standalone: true, imports: [CommonModule], templateUrl: './app.component.html', styleUrl: '../styles.css' })
export class AppComponent {
  private readonly apiBase = 'http://localhost:5078';
  dateRange = signal('Last 30 days');
  accounts = signal<SocialAccount[]>([]);
  content = signal<ContentItem[]>([]);
  selected = signal('all');
  loading = signal(true);
  error = signal('');
  theme = signal('dark');
  report = signal<any>(null);
  overview = signal<any>(null);
  nav = signal('Overview');
  syncing = signal(false);
  notice = signal('');

  constructor(private http: HttpClient) {
    this.loadDashboard();
    this.http.get<any>(`${this.apiBase}/api/reports/daily`).subscribe({
      next: report => this.report.set(report),
      error: () => this.report.set(null)
    });
  }

  filteredContent = computed(() => {
    if (this.selected() !== 'all') return this.content().filter(c => c.accountId === this.selected());
    if (this.nav() === 'Instagram') return this.content().filter(c => c.platform === 'Instagram');
    if (this.nav() === 'YouTube') return this.content().filter(c => c.platform === 'YouTube');
    return this.content();
  });

  loadDashboard() {
    this.loading.set(true);
    this.error.set('');
    this.http.get<any>(`${this.apiBase}/api/dashboard`).subscribe({
      next: dashboard => {
        this.overview.set(dashboard);
        this.accounts.set(dashboard.accounts ?? []);
        this.content.set(dashboard.topContent ?? []);
        this.loading.set(false);
      },
      error: () => {
        this.error.set('The dashboard API is unavailable. Confirm the .NET backend is running on port 5078.');
        this.loading.set(false);
      }
    });
  }

  selectAccount(id: string) {
    this.selected.set(id);
    this.nav.set('Overview');
    if (id === 'all') {
      this.loadDashboard();
      return;
    }

    this.loading.set(true);
    this.error.set('');
    this.http.get<any>(`${this.apiBase}/api/accounts/${id}/dashboard`).subscribe({
      next: dashboard => {
        this.overview.set(dashboard);
        this.content.set(dashboard.content ?? []);
        this.loading.set(false);
      },
      error: () => {
        this.error.set('This account dashboard could not be loaded.');
        this.loading.set(false);
      }
    });
  }

  setNav(value: string) {
    this.nav.set(value);
    if (value === 'Instagram' || value === 'YouTube') {
      this.selected.set('all');
      this.loading.set(true);
      this.error.set('');
      this.http.get<any>(`${this.apiBase}/api/dashboard`).subscribe({
        next: dashboard => {
          this.overview.set(dashboard);
          this.accounts.set(dashboard.accounts ?? []);
          this.content.set(dashboard.topContent ?? []);
          this.loading.set(false);
        },
        error: () => {
          this.error.set('Platform content could not be loaded.');
          this.loading.set(false);
        }
      });
    }
  }

  setDateRange(value: string) {
    this.dateRange.set(value);
  }

  syncAll() {
    this.syncing.set(true);
    window.setTimeout(() => {
      this.syncing.set(false);
      this.notice.set('Demo synchronization complete');
      window.setTimeout(() => this.notice.set(''), 2500);
    }, 700);
  }

  compact(value: number | null | undefined): string {
    if (value === null || value === undefined) return 'Unavailable';
    if (value >= 1_000_000) return `${(value / 1_000_000).toFixed(1)}M`;
    if (value >= 1000) return `${(value / 1000).toFixed(1)}K`;
    return `${value}`;
  }

  percentage(value: number | null | undefined): string {
    return value === null || value === undefined ? 'Unavailable' : `${Number(value.toFixed(1))}%`;
  }

  toggleTheme() {
    this.theme.set(this.theme() === 'dark' ? 'light' : 'dark');
  }
}
