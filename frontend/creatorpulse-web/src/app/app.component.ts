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
  lastSyncedAtUtc?: string;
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

interface Feedback {
  sample:number; positive:number; negative:number; neutral:number; recurring:number|null;
  requests:number; repeated:number; from:string|null; through:string|null;
  questions:{text:string;count:number}[]; topics:string[];
}
interface Evidence {
  history:{at:string; facts:{followers:number|null; publications:number|null; totalViews:number|null;
    watchMinutes:number|null; period:string|null; geography:Record<string,number>; missing:string[]}}[];
  renewed?:{title:string;gain:number;since:string;until:string};
  notes:{id:string;text:string}[];
  runs:{startedAtUtc:string;status:string;error?:string}[];
}
interface AiAnalysis {
  audience?:Feedback;
  per_item?:Record<string,Feedback>;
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
  confirmation = signal('');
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

  facts = signal<Evidence|null>(null);
  choices = signal<{choice:string;name:string;handle:string}[]>([]);
  daily = signal<Record<string,AiAnalysis>>({});
  growth = computed(() => {
    const pair = this.facts()?.history;
    if (!pair || pair.length<2 || pair[0].facts.followers==null || pair[1].facts.followers==null) return null;
    return pair[0].facts.followers - pair[1].facts.followers;
  });
  private write(path:string, body:object, done:()=>void, method='POST') {
    const revision = this.revision;
    const failed = () => { if (revision===this.revision) this.notice.set('Could not save. Check the account, connection limit and service status.'); };
    this.http.get<{requestToken:string}>('/api/auth/csrf').subscribe({
      next: csrf => {
        if (revision !== this.revision) return;
        this.http.request(method,path,{body,headers:{'X-CSRF-TOKEN':csrf.requestToken}})
          .subscribe({next:()=>{ if(revision===this.revision) done(); },error:failed});
      },error:failed
    });
  }
  chooseChannel(choice:string) {
    this.write('/api/providers/youtube/choices/'+choice,{},()=>{
      this.choices.set([]);
      this.notice.set('Channel connected. The first sync is queued.');
      this.setNav('Connected Accounts');
    });
  }
  note(text:string,id?:string) {
    this.write('/api/accounts/'+this.selected()+'/evidence/notes'+(id?'/'+id:''),{text},
      ()=>this.loadDashboard(),id?'DELETE':'POST');
  }
  competitors = signal<{channelId:string;name:string;image:string;subscribers:number|null;updated:string;title?:string;published?:string;views?:number;likes?:number;comments?:number}[]>([]);
  watchMessage = signal('');
  watch(handle: string, remove = false) {
    const revision = this.revision;
    const url = '/api/accounts/' + this.selected() + '/competitors';
    this.http.get<{requestToken:string}>('/api/auth/csrf').subscribe(csrf => {
      if (revision !== this.revision) return;
      const headers = {'X-CSRF-TOKEN':csrf.requestToken};
      this.http.request(remove ? 'DELETE' : 'POST', remove ? url + '/' + encodeURIComponent(handle) : url,
        {headers, body: remove ? null : {handle}}).subscribe({
          next: () => { if (revision === this.revision) this.loadDashboard(); },
          error: () => this.watchMessage.set('Check the handle, API key and watchlist limit. Duplicate channels are skipped.')
        });
    });
  }
  private revision = 0;
  archive = signal<ContentItem[]>([]);
  standout = computed(() => {
    const rows = this.archive();
    const metric = rows.some(x => x.views != null) ? 'views' : 'likes';
    const item = rows.filter(x => x[metric] != null).sort((a,b) => b[metric]! - a[metric]!)[0];
    return item ? {item, metric, value:item[metric]} : null;
  });

  disconnect(account: SocialAccount, revoke = false) {
    if (revoke && !confirm('Revoking Google access can affect other channels under the same grant. Continue?')) return;
    if (!confirm('Disconnect ' + account.name + ' and delete its local analytics?')) return;
    this.http.get<{requestToken:string}>('/api/auth/csrf').subscribe(csrf =>
      this.http.delete('/api/providers/' + account.platform + '/' + account.id + (revoke ? '?revoke=true' : ''),
        {headers:{'X-CSRF-TOKEN':csrf.requestToken}}).subscribe({
          next: () => this.selectAccount('all'),
          error: () => this.error.set('Could not disconnect the account.')
        }));
  }

  loadDashboard() {
    const revision = ++this.revision;
    this.archive.set([]);
    this.content.set([]);
    this.history.set([]);
    this.overview.set(null);
    this.report.set(null);
    this.aiAnalysis.set(null);
    this.selectedContent.set(null);
    this.aiLoading.set(false);
    this.detailLoading.set(false);
    if (!this.authenticatedUser()) return;
    this.loading.set(true);
    this.error.set('');
    const params = this.queryParams();
    const accountId = this.selected();
    this.competitors.set([]);
    this.watchMessage.set('');
    this.facts.set(null);
    this.aiError.set('');
    this.detailError.set('');
    this.daily.set({});
    if (this.selectedAccount()?.mode === 'Live') {
      this.http.get<Evidence>('/api/accounts/' + accountId + '/evidence').subscribe({
        next: data => { if (revision===this.revision) this.facts.set(data); },
        error: () => { if (revision===this.revision) this.notice.set('Account history is unavailable.'); }
      });
      this.http.get<AiAnalysis | null>('/api/accounts/' + accountId + '/briefing').subscribe(result => {
        if (revision === this.revision) this.aiAnalysis.set(result);
      });
      if (this.selectedPlatform() === 'youtube') {
        this.http.get<ReturnType<typeof this.competitors>>('/api/accounts/' + accountId + '/competitors')
          .subscribe(rows => { if (revision === this.revision) this.competitors.set(rows); });
      }
    }
    const dashboardUrl = accountId === 'all'
      ? `${this.apiBase}/api/dashboard?${params}`
      : `${this.apiBase}/api/accounts/${encodeURIComponent(accountId)}/dashboard?${params}`;
    const contentUrl = `${this.apiBase}/api/content?${params}`;
    const historyUrl = `${this.apiBase}/api/metrics/history?${params}`;
    const reportUrl = `${this.apiBase}/api/reports/daily?${params}`;

    forkJoin({
      directory: this.http.get<SocialAccount[]>('/api/accounts'),
      archive: accountId === 'all' ? of([] as ContentItem[]) : this.http.get<ContentItem[]>('/api/accounts/' + accountId + '/content'),
      dashboard: this.http.get<DashboardResponse>(dashboardUrl, { withCredentials: true }),
      content: this.http.get<ContentItem[]>(contentUrl, { withCredentials: true }),
      history: this.http.get<{ metric: string; points: MetricPoint[] }>(historyUrl, { withCredentials: true }),
      report: this.http.get<DailyBriefing>(reportUrl, { withCredentials: true })
    }).subscribe({
      next: result => {
        if (revision !== this.revision) return;
        this.archive.set(result.archive);
        this.overview.set(result.dashboard);
        this.accounts.set(result.directory);
        if (accountId==='all' && this.nav()==='Overview') {
          for (const entry of result.directory.filter(x=>x.mode==='Live')) {
            this.http.get<AiAnalysis|null>('/api/accounts/'+entry.id+'/briefing').pipe(catchError(()=>of(null)))
              .subscribe(data=>{if(data && revision===this.revision) this.daily.update(prev=>({...prev,[entry.id]:data}));});
          }
        }
        this.content.set(result.content);
        this.history.set(result.history.points);
        this.report.set(result.report);
        this.loading.set(false);
      },
      error: (failure: HttpErrorResponse) => {
        if (revision !== this.revision) return;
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
    if (mode === 'register' && this.authPassword() !== this.confirmation()) {
      this.authError.set('Passwords must match.');
      return;
    }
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
            ...(mode === 'register' ? { displayName: this.authDisplayName(), confirmPassword: this.confirmation() } : {})
          };
          this.http.post<AuthenticatedUser>(`${this.apiBase}/api/auth/${path}`, payload, {
            headers,
            withCredentials: true
          }).subscribe({
            next: user => {
              this.authenticatedUser.set(user);
              this.authBusy.set(false);
              this.authPassword.set('');
              this.confirmation.set('');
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
    if (query.has('selectChannel')) {
      this.http.get<ReturnType<typeof this.choices>>('/api/providers/youtube/choices').subscribe(options=>{
        this.choices.set(options);
        if (!options.length) this.notice.set('Channel selection expired. Connect again.');
      });
      window.history.replaceState({},document.title,window.location.pathname);
      return;
    }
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
      this.notice.set(error === 'account-limit' ? 'Two accounts per platform allowed. Disconnect one and retry.' : error === 'authorization-denied'
        ? 'Provider authorization was cancelled or denied.'
        : 'Account connection failed. Check provider setup and try again.');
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
    ++this.revision;
    this.selected.set('all');
    this.archive.set([]);
    this.selectedContent.set(null);
    this.aiAnalysis.set(null);
    this.authenticatedUser.set(null);
    this.facts.set(null);
    this.daily.set({});
    this.choices.set([]);
    this.notice.set('');
    this.nav.set('Overview');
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

  selectAccount(id: string, target = "Overview") {
    this.selected.set(id);
    this.nav.set(target);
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
    const revision = this.revision;
    this.detailLoading.set(true);
    this.detailError.set('');
    this.http.get<ContentItem>(`${this.apiBase}/api/content/${encodeURIComponent(item.id)}`, {
      withCredentials: true
    }).subscribe({
      next: detail => {
        if (revision !== this.revision) return;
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
    const revision = this.revision;
    this.aiLoading.set(true);
    this.aiError.set('');
    this.http.get<{ requestToken: string }>('/api/auth/csrf', { withCredentials: true }).subscribe({
      next: csrf => this.http.post<AiAnalysis>(`/api/accounts/${encodeURIComponent(this.selected())}/intelligence`, {}, {
        headers: new HttpHeaders({ 'X-CSRF-TOKEN': csrf.requestToken }),
        withCredentials: true
      }).subscribe({
        next: result => {
          if (revision !== this.revision) return;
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
