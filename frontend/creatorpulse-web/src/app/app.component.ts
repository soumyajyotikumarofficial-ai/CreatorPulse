import { Component, computed, signal, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpClient, HttpHeaders, HttpErrorResponse } from '@angular/common/http';
import { catchError, forkJoin, of } from 'rxjs';

interface SocialAccount {
  id: string;
  platform: string;
  name: string;
  handle: string;
  profileImage: string;
  followers: number | null;
  status: string;
  mode: string;
}

interface ContentItem {
  id: string;
  accountId: string;
  platform: string;
  title: string;
  format: string;
  thumbnail: string;
  publishedAt: string;
  views: number | null;
  likes: number | null;
  comments: number | null;
  reach: number | null;
  engagementRate: number | null;
  topics: string[];
}

interface MetricPoint {
  date: string;
  value: number;
}

interface AuthOptions {
  demoLoginEnabled: boolean;
  googleLoginEnabled: boolean;
}

interface ProviderStatus {
  youTubeConfigured: boolean;
}

interface AuthenticatedUser {
  id: string;
  email: string;
  displayName: string;
}

interface DashboardResponse {
  demo?: boolean;
  accounts?: SocialAccount[];
  followers?: number | null;
  subscribers?: number | null;
  totalInstagramFollowers?: number | null;
  totalYouTubeSubscribers?: number | null;
  monthlyReach?: number | null;
  averageEngagement?: number | null;
}

interface DailyBriefing {
  summary: string;
  recommendations: { title: string; action: string; evidence: string; priority: string }[];
  emergingTopics: string[];
  sentiment: { text: string; sentiment: string; count: number }[];
}

interface AiAnalysis {
  provider: string;
  summary: string;
  recommendations: { title: string; action: string; evidence: string; priority: string }[];
  limitations: string[];
  analysisTimestampUtc?: string;
  dataSampleSize?: number;
}

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule],
  templateUrl: './app.component.html',
  changeDetection: ChangeDetectionStrategy.Eager,
  styleUrl: '../styles.css'
})
export class AppComponent {
  private readonly apiBase = '';
  authOptions = signal<AuthOptions>({ demoLoginEnabled: false, googleLoginEnabled: false });
  authenticatedUser = signal<AuthenticatedUser | null>(null);
  authChecking = signal(true);
  authMode = signal<'login' | 'register'>('login');
  authEmail = signal('');
  authPassword = signal('');
  authDisplayName = signal('');
  authBusy = signal(false);
  authError = signal('');
  providerStatus = signal<ProviderStatus>({ youTubeConfigured: false });
  providerStatusLoading = signal(true);
  providerStatusError = signal('');
  collapsed = signal(false);
  mobileNavOpen = signal(false);
  dateRange = signal(30);
  accounts = signal<SocialAccount[]>([]);
  content = signal<ContentItem[]>([]);
  history = signal<MetricPoint[]>([]);
  selected = signal('all');
  selectedContent = signal<ContentItem | null>(null);
  loading = signal(true);
  detailLoading = signal(false);
  error = signal('');
  detailError = signal('');
  theme = signal('light');
  report = signal<DailyBriefing | null>(null);
  aiAnalysis = signal<AiAnalysis | null>(null);
  aiLoading = signal(false);
  aiError = signal('');
  overview = signal<DashboardResponse | null>(null);
  nav = signal('Overview');
  syncing = signal(false);
  notice = signal('');
  isDemo = computed(() => this.accounts().length > 0 && this.accounts().every(account => account.mode === 'Demo'));
  greeting = computed(() => {
    const hour = new Date().getHours();
    const salutation = hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening';
    return `${salutation}, ${this.authenticatedUser()?.displayName.split(' ')[0] ?? 'Creator'}`;
  });

  selectedAccount = computed(() => this.accounts().find(account => account.id === this.selected()) ?? null);
  instagramAccountCount = computed(() =>
    this.accounts().filter(account => account.platform.toLowerCase() === 'instagram').length);
  youtubeAccountCount = computed(() =>
    this.accounts().filter(account => account.platform.toLowerCase() === 'youtube').length);
  selectedPlatform = computed(() => {
    if (this.nav() === 'Instagram') return 'instagram';
    if (this.nav() === 'YouTube') return 'youtube';
    return this.selectedAccount()?.platform.toLowerCase() ?? null;
  });
  historyPath = computed(() => {
    const points = this.history();
    if (points.length < 2) return '';

    const values = points.map(point => point.value);
    const min = Math.min(...values);
    const max = Math.max(...values);
    const range = max - min || 1;
    return points.map((point, index) => {
      const x = index * 700 / (points.length - 1);
      const y = 170 - (point.value - min) / range * 150;
      return `${index === 0 ? 'M' : 'L'}${x.toFixed(1)} ${y.toFixed(1)}`;
    }).join(' ');
  });

  constructor(private readonly http: HttpClient) {
    this.readProviderRedirectResult();
    this.checkAuthentication();
  }

  filteredContent = computed(() => {
    const platform = this.selectedPlatform();
    if (!platform) return this.content();
    return this.content().filter(item => item.platform.toLowerCase() === platform);
  });

  loadDashboard() {
    if (!this.authenticatedUser()) return;
    this.loading.set(true);
    this.error.set('');
    const params = this.queryParams();
    const accountId = this.selected();
    const dashboardUrl = accountId === 'all'
      ? `${this.apiBase}/api/dashboard?${params}`
      : `${this.apiBase}/api/accounts/${encodeURIComponent(accountId)}/dashboard?${params}`;
    const contentUrl = `${this.apiBase}/api/content?${params}`;
    const historyUrl = `${this.apiBase}/api/metrics/history?${params}`;
    const reportUrl = `${this.apiBase}/api/reports/daily?${params}`;

    forkJoin({
      dashboard: this.http.get<DashboardResponse>(dashboardUrl, { withCredentials: true }),
      content: this.http.get<ContentItem[]>(contentUrl, { withCredentials: true }),
      history: this.http.get<{ metric: string; points: MetricPoint[] }>(historyUrl, { withCredentials: true }),
      report: this.http.get<DailyBriefing>(reportUrl, { withCredentials: true })
    }).subscribe({
      next: result => {
        this.overview.set(result.dashboard);
        if (result.dashboard.accounts) this.accounts.set(result.dashboard.accounts);
        this.content.set(result.content);
        this.history.set(result.history.points);
        this.report.set(result.report);
        this.loading.set(false);
      },
      error: (failure: HttpErrorResponse) => {
        if (failure.status === 401) this.authenticatedUser.set(null);
        this.error.set(failure.status === 401
          ? 'Your session has expired. Sign in again.'
          : 'Dashboard data could not be loaded. Your session is unchanged.');
        this.loading.set(false);
      }
    });
  }

  private checkAuthentication() {
    forkJoin({
      options: this.http.get<AuthOptions>(`${this.apiBase}/api/auth/options`, { withCredentials: true }),
      user: this.http.get<AuthenticatedUser>(`${this.apiBase}/api/auth/me`, { withCredentials: true })
        .pipe(catchError(() => of(null)))
    }).subscribe({
      next: ({ options, user }) => {
        this.authOptions.set(options);
        this.authenticatedUser.set(user);
        this.authChecking.set(false);
        if (user) {
          this.loadDashboard();
          this.loadProviderStatus();
        }
      },
      error: () => {
        this.authChecking.set(false);
        this.authError.set('CreatorPulse could not connect to the .NET API. Start the backend and retry.');
      }
    });
  }

  setAuthMode(mode: 'login' | 'register') {
    this.authMode.set(mode);
    this.authError.set('');
  }

  authenticate(mode: 'login' | 'register' | 'demo') {
    if (this.authBusy()) return;
    this.authBusy.set(true);
    this.authError.set('');
    this.http.get<{ requestToken: string }>(`${this.apiBase}/api/auth/csrf`, { withCredentials: true })
      .subscribe({
        next: csrf => {
          const headers = new HttpHeaders({ 'X-CSRF-TOKEN': csrf.requestToken });
          const path = mode === 'demo' ? 'demo' : mode;
          const payload = mode === 'demo' ? {} : {
            email: this.authEmail(),
            password: this.authPassword(),
            ...(mode === 'register' ? { displayName: this.authDisplayName() } : {})
          };
          this.http.post<AuthenticatedUser>(`${this.apiBase}/api/auth/${path}`, payload, {
            headers,
            withCredentials: true
          }).subscribe({
            next: user => {
              this.authenticatedUser.set(user);
              this.authBusy.set(false);
              this.authPassword.set('');
              this.error.set('');
              this.loadDashboard();
              this.loadProviderStatus();
            },
            error: () => {
              this.authBusy.set(false);
              this.authError.set(mode === 'login'
                ? 'Sign-in failed. Check your email and password.'
                : mode === 'register'
                  ? 'Registration failed. Check the form and password requirements.'
                  : 'Demo sign-in is currently unavailable.');
            }
          });
        },
        error: () => {
          this.authBusy.set(false);
          this.authError.set('Could not establish a secure sign-in request. Retry.');
        }
      });
  }

  signInWithGoogle() {
    window.location.assign(`${this.apiBase}/api/auth/google`);
  }

  connectYouTube() {
    if (!this.providerStatus().youTubeConfigured || this.isDemo()) return;
    window.location.assign(`${this.apiBase}/api/providers/youtube/authorize`);
  }

  private loadProviderStatus() {
    this.providerStatusLoading.set(true);
    this.providerStatusError.set('');
    this.http.get<ProviderStatus>(`${this.apiBase}/api/providers/status`).subscribe({
      next: status => {
        this.providerStatus.set(status);
        this.providerStatusLoading.set(false);
      },
      error: () => {
        this.providerStatusError.set('YouTube connection status could not be checked. Retry after the API is available.');
        this.providerStatusLoading.set(false);
      }
    });
  }

  private readProviderRedirectResult() {
    const query = new URLSearchParams(window.location.search);
    const provider = query.get('providerConnected');
    const error = query.get('providerError');

    if (provider?.toLowerCase() === 'youtube') {
      const channels = Number(query.get('channels'));
      this.notice.set(Number.isSafeInteger(channels) && channels > 0
        ? `Connected or refreshed ${channels} YouTube channel${channels === 1 ? '' : 's'}.`
        : 'Google authorization completed, but no YouTube channels were returned.');
    } else if (provider) {
      this.notice.set(`${this.platformLabel(provider)} connected successfully.`);
    } else if (error) {
      this.notice.set(error === 'authorization-denied'
        ? 'Google authorization was cancelled or denied.'
        : 'YouTube could not be connected. Check the Google OAuth setup and try again.');
    } else {
      return;
    }

    window.history.replaceState({}, document.title, window.location.pathname + window.location.hash);
  }

  logout() {
    this.http.get<{ requestToken: string }>(`${this.apiBase}/api/auth/csrf`, { withCredentials: true })
      .subscribe({
        next: csrf => this.http.post(`${this.apiBase}/api/auth/logout`, {}, {
          headers: new HttpHeaders({ 'X-CSRF-TOKEN': csrf.requestToken }),
          withCredentials: true
        }).subscribe({
          next: () => this.finishLogout(),
          error: () => this.authError.set('Sign-out failed. Retry.')
        }),
        error: () => this.authError.set('Could not establish a secure sign-out request.')
      });
  }

  private finishLogout() {
    this.authenticatedUser.set(null);
    this.accounts.set([]);
    this.content.set([]);
    this.history.set([]);
    this.report.set(null);
    this.overview.set(null);
    this.authError.set('');
  }

  private queryParams(): string {
    const throughDate = new Date();
    const fromDate = new Date(throughDate);
    fromDate.setDate(fromDate.getDate() - this.dateRange());
    const params = new URLSearchParams({
      fromDate: fromDate.toISOString().slice(0, 10),
      throughDate: throughDate.toISOString().slice(0, 10)
    });
    if (this.selected() !== 'all') params.set('accountId', this.selected());
    else if (this.nav() === 'Instagram') params.set('platform', 'Instagram');
    else if (this.nav() === 'YouTube') params.set('platform', 'YouTube');
    return params.toString();
  }

  selectAccount(id: string) {
    this.selected.set(id);
    this.nav.set('Overview');
    this.loadDashboard();
  }

  setNav(value: string) {
    this.nav.set(value);
    this.mobileNavOpen.set(false);
    if (value === 'Instagram' || value === 'YouTube') this.selected.set('all');
    if (value === 'Overview') this.selected.set('all');
    this.loadDashboard();
  }

  setDateRange(days: number) {
    this.dateRange.set(days);
    this.loadDashboard();
  }

  openContent(item: ContentItem) {
    this.detailLoading.set(true);
    this.detailError.set('');
    this.http.get<ContentItem>(`${this.apiBase}/api/content/${encodeURIComponent(item.id)}`, {
      withCredentials: true
    }).subscribe({
      next: detail => {
        this.selectedContent.set(detail);
        this.detailLoading.set(false);
      },
      error: () => {
        this.detailError.set('Content details could not be loaded.');
        this.detailLoading.set(false);
      }
    });
  }

  closeContent() {
    this.selectedContent.set(null);
    this.detailError.set('');
  }

  syncAll() {
    const liveAccounts = this.accounts().filter(account => account.mode !== 'Demo');
    if (liveAccounts.length === 0) {
      this.notice.set('Demo data is static; synchronization is unavailable in demo mode.');
      window.setTimeout(() => this.notice.set(''), 3000);
      return;
    }
    this.syncing.set(true);
    this.http.get<{ requestToken: string }>('/api/auth/csrf', { withCredentials: true }).subscribe({
      next: csrf => {
        const headers = new HttpHeaders({ 'X-CSRF-TOKEN': csrf.requestToken });
        const requests = liveAccounts.map(account =>
          this.http.post(`/api/providers/${account.platform.toLowerCase()}/${account.id}/sync`, {}, {
            headers,
            withCredentials: true
          }).pipe(catchError(() => of(null))));
        forkJoin(requests).subscribe({
          next: results => {
            this.syncing.set(false);
            const successes = results.filter(result => result !== null).length;
            const failures = results.length - successes;
            this.notice.set(failures === 0
              ? `${successes} account${successes === 1 ? '' : 's'} synchronized successfully.`
              : `${successes} succeeded; ${failures} failed. Reauthorize failed accounts.`);
            this.loadDashboard();
          },
          error: () => {
            this.syncing.set(false);
            this.notice.set('One or more provider synchronizations failed.');
          }
        });
      },
      error: () => this.syncing.set(false)
    });
  }

  runAiAnalysis() {
    if (!this.selectedAccount() && this.selected() !== 'all') {
      this.aiError.set('Select an account before running analysis.');
      return;
    }
    if (this.selected() === 'all') {
      this.aiError.set('Select an individual account for account-isolated AI analysis.');
      return;
    }
    this.aiLoading.set(true);
    this.aiError.set('');
    this.http.get<{ requestToken: string }>('/api/auth/csrf', { withCredentials: true }).subscribe({
      next: csrf => this.http.post<AiAnalysis>(`/api/accounts/${encodeURIComponent(this.selected())}/intelligence`, {}, {
        headers: new HttpHeaders({ 'X-CSRF-TOKEN': csrf.requestToken }),
        withCredentials: true
      }).subscribe({
        next: result => {
          this.aiAnalysis.set(result);
          this.aiLoading.set(false);
        },
        error: () => {
          this.aiLoading.set(false);
          this.aiError.set('AI analysis could not be completed. Confirm Gemini or deterministic AI provider configuration.');
        }
      }),
      error: () => {
        this.aiLoading.set(false);
        this.aiError.set('Could not establish a secure AI request.');
      }
    });
  }

  platformLabel(platform: string): string {
    return platform.toLowerCase() === 'youtube' ? 'YouTube' : 'Instagram';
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
