import { Reading, recordVisit, trendLine } from './audience-history';
import { MetricCounter } from './metric-counter';
import { Component, computed, signal, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpClient, HttpHeaders, HttpErrorResponse } from '@angular/common/http';
import { catchError, forkJoin, of, timer, exhaustMap, finalize } from 'rxjs';

interface PublicChannel {posts?:number|null;channelId:string;name:string;image:string;subscribers:number|null;updated:string;title?:string;published?:string;views?:number;likes?:number;comments?:number}

interface RegionChart {
  regions:{name:string;code:string}[];
  code:string|null;
  chart:{updated:string;videos:{id:string;creator:string;title:string;image:string|null;published:string;views:number|null;likes:number|null;comments:number|null}[]}|null;
}
interface Change {questions:number|null;start:string;matched:number;views:number|null;newPosts:number}
interface SocialAccount {
  externalId?: string;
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
  externalId?: string;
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

type ChartMetric = 'reach' | 'views' | 'likes' | 'comments';

interface MetricPoint {
  date: string;
  value: number;
}

interface AuthOptions {
  demoLoginEnabled: boolean;
  googleLoginEnabled: boolean;
}

interface ProviderStatus {
  instagramConfigured?:boolean;
  facebookLoginRequired?:boolean;
  instagramHostMismatch?:boolean;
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

interface CommentHighlight { excerpt:string; reason:string; occurrences:number }

interface Feedback {
  standout?: CommentHighlight | null;
  review?: CommentHighlight[];
  requestedTopics?:{term:string;count:number}[];
  sample:number; positive:number; negative:number; neutral:number; recurring:number|null;
  requests:number; repeated:number; from:string|null; through:string|null;
  questions:{text:string;count:number}[]; topics:string[];
}
interface IdeaTrial {
  id:string; created:string; title:string; action:string; evidence:string;
  postId:string|null; postTitle:string|null; views:number|null; median:number|null; peers:number; status:string;
}
interface Evidence {
  review?:{since:string;until:string;previous:Change|null;week:Change|null;uploads:number;best:{title:string;views:number}|null;questions:number|null};
  experiments?:IdeaTrial[];
  briefing?:string;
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
  recommendations: { title: string; action: string; evidence: string; priority: string; caution?:string; hook?:string;measure?:string }[];
  limitations: string[];
  analysisTimestampUtc?: string;
  dataSampleSize?: number;
}

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule,MetricCounter],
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
  dateRange = signal(0);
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
  isDemo = computed(() => this.accounts().some(account => account.mode === 'Demo'));
  visitMessage=signal('');
  private visitKey='';
  private baseline=new Map<string,number>();
  private visitRows=signal<Record<string,Reading[]>>({});
  private updateVisits(directory:SocialAccount[]){
    const user=this.authenticatedUser();
    if(!user)return;
    if(user.id!==this.visitKey){
      this.visitKey=user.id;
      this.baseline.clear();
    }
    const series:Record<string,Reading[]>={};
    const changes:{delta:number;text:string}[]=[];
    for(const platform of ['youtube','instagram']){
      const group=directory.filter(a=>a.mode==='Live' && a.platform.toLowerCase()===platform);
      if(!group.length || group.some(a=>a.followers==null))continue;
      const total=group.reduce((v,a)=>v+a.followers!,0);
      const ids=group.map(a=>a.id).sort().join(',');
      const rows=recordVisit('cp-audience-'+user.id+'-'+platform,ids,total);
      series[platform]=rows;
      if(!this.baseline.has(ids))this.baseline.set(ids,rows.at(-1)?.value===total && rows.at(-1)!.at>=this.visitStart ? rows.at(-2)?.value??total : total);
      const delta=total-this.baseline.get(ids)!;
      const name=platform==='youtube'?'YouTube subscribers':'Instagram followers';
      if(delta)changes.push({delta,text:name+' '+(delta>0?'+':'')+delta.toLocaleString()+' since your last visit here'});
    }
    this.visitRows.set(series);
    this.visitMessage.set(changes.sort((a,b)=>Math.abs(b.delta)-Math.abs(a.delta))[0]?.text??'');
  }
  private readonly visitStart=Date.now();
  audienceLines=computed(()=>{
    const data=this.visitRows();
    const history=this.facts()?.history??[];
    const account=history.flatMap(h=>h.facts.followers!=null && Number.isFinite(Date.parse(h.at))
      ? [{at:Date.parse(h.at),value:h.facts.followers}]:[]);
    return {
      account:trendLine(account,'Synced audience'),
      youtube:trendLine(data['youtube']??[],'YouTube subscribers · visits'),
      instagram:trendLine(data['instagram']??[],'Instagram followers · visits')
    };
  });
  analysisInput=computed(()=>{
    const posts=this.archive().slice(0,150);
    const measured=posts.filter(p=>p.views!=null);
    const comments=posts.filter(p=>p.comments!=null);
    const audience=this.aiAnalysis()?.audience;
    return {count:posts.length,views:measured.length?measured.reduce((n,p)=>n+p.views!,0):null,
      comments:comments.length?comments.reduce((n,p)=>n+p.comments!,0):null,
      question:audience?.questions?.[0]?.text?.slice(0,96)};
  });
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
    if (this.nav() === 'Trending') return this.trendPlatform();
    if (this.nav() === 'Instagram') return 'instagram';
    if (this.nav() === 'YouTube') return 'youtube';
    return this.selectedAccount()?.platform.toLowerCase() ?? null;
  });
  chartWindow = computed(() => {
    const end = new Date();
    const start = new Date(end);
    if (!this.dateRange()) {
      const dates = this.filteredContent().map(p => p.publishedAt.slice(0,10)).sort();
      if (dates.length > 1 && dates[0] !== dates[dates.length-1])
        return {fromDate:dates[0], throughDate:dates[dates.length-1]};
      if (dates.length) end.setTime(Date.parse(dates[0]));
    }
    start.setTime(end.getTime() - ((this.dateRange() || 30) - 1) * 86400000);
    return {fromDate: start.toISOString().slice(0,10), throughDate: end.toISOString().slice(0,10)};
  });

  reachExplanation = computed(() => {
    const posts = this.filteredContent();
    if (!posts.length) {
      if (this.archive().length) return 'Reach unavailable. No synced posts fall within these dates. Try a longer range.';
      return 'Reach unavailable. No posts have synced for this selection. Check the last sync or publish a first post.';
    }
    const measured = posts.filter(p => p.reach != null);
    if (!measured.length && this.selectedPlatform() === 'youtube')
      return 'Reach unavailable. YouTube supplied no unique viewer count for these videos. Subscribers are channel followers and views can include repeat plays. Check YouTube Studio for estimated unique viewers.';
    if (!measured.length) return 'Reach unavailable. The synced post data does not include reach. Views and likes cannot tell us how many distinct accounts saw a post.';
    const coverage = measured.length + ' of ' + posts.length + ' posts have reach data.';
    if (measured.every(p => p.reach === 0)) return 'Reach is 0 because every measured post reported zero at the latest sync. ' + coverage +
      ' The data does not explain why. Check visibility and native insights, then sync again after reporting updates.';
    return coverage + ' Each point sums the latest available reach for posts published that day. Missing values are excluded.';
  });

  readonly metrics: ChartMetric[] = ['reach','views','likes','comments'];
  chosenMetric = signal<ChartMetric | null>(null);
  metricStats = computed(() => this.metrics.map(metric => {
    const values = this.filteredContent().flatMap(p => p[metric] == null ? [] : [p[metric]])
      .sort((a,b) => a-b);
    const n = values.length;
    const median = n ? (values[Math.floor((n-1)/2)] + values[Math.floor(n/2)]) / 2 : null;
    return {metric, count:n, median, total:n ? values.reduce((a,b) => a+b,0) : null};
  }));
  displayedStats=computed(()=>this.metricStats().filter(s=>s.metric!=='reach'||s.count>0));
  reachCard=computed(()=>{
    if(this.selectedAccount() && this.selectedPlatform()==='youtube'){
      const report=this.studioReach();
      if(report)return {label:'Unique reach',value:report.count,source:'YouTube Studio · '+report.from+' – '+report.to};
    }
    const measured=this.metricStats().find(s=>s.metric==='reach');
    if(measured?.total!=null)return {label:'Published content reach',value:measured.total,source:'Summed across '+measured.count+' measured posts'};
    const estimate=this.modeledReach();
    if(this.selectedAccount() && this.selectedPlatform()==='youtube' && estimate!=null)
      return {label:'Estimated reach',value:estimate,source:'Based on your assumed plays per person'};
    return null;
  });
  videoViews = computed(() => this.metricStats().find(s => s.metric === 'views')!);
  chart = computed(() => {
    const posts = this.filteredContent();
    const metric = this.chosenMetric() ?? this.displayedStats().find(s => s.count)?.metric ?? 'views';
    const dates = new Map<string, number>();
    for (const post of posts) {
      const value = post[metric];
      if (value == null) continue;
      const date = post.publishedAt.slice(0,10);
      dates.set(date, (dates.get(date) ?? 0) + value);
    }
    const max = Math.max(0, ...dates.values());
    const points = [...dates].sort(([a],[b]) => a.localeCompare(b)).map(([date,value]) => ({
      date, value, percent: max ? 100 * value / max : 0
    }));
    return {metric, points};
  });

  readonly today = new Date().toISOString().slice(0,10);
  private reachInputs = signal<Record<string, Partial<Record<'people'|'from'|'to'|'plays'|'frequency',string>>>>({});
  reachInput = computed(() => this.reachInputs()[this.selected()] ?? {});
  editReach(key:'people'|'from'|'to'|'plays'|'frequency', value:string) {
    const id = this.selected();
    this.reachInputs.update(rows => ({...rows, [id]:{...rows[id],[key]:value}}));
  }
  clearReach() {
    this.reachInputs.update(rows => ({...rows, [this.selected()]:{}}));
  }
  studioReach = computed(() => {
    const {from,to,people,plays} = this.reachInput();
    if (!from || !to || to < from || to > this.today || !people?.trim()) return null;
    const count = Number(people);
    if (!Number.isSafeInteger(count) || count < 0) return null;
    const views = Number(plays);
    return {count, from, to, ratio: count > 0 && Number.isSafeInteger(views) && views > 0 ? views/count : null};
  });
  modeledReach = computed(() => {
    const frequency = Number(this.reachInput().frequency);
    const views = this.videoViews().total;
    if (!Number.isFinite(frequency) || frequency < 1 || !views || frequency > views) return null;
    return Math.round(views / frequency);
  });

  videoAnalysis = computed(() => {
    const videos = this.filteredContent().filter(p => p.views != null);
    const complete = videos.filter(p => p.likes != null && p.comments != null);
    const views = videos.reduce((sum,p) => sum + p.views!, 0);
    const matchedViews = complete.reduce((sum,p) => sum + p.views!, 0);
    const interactions = complete.reduce((sum,p) => sum + p.likes! + p.comments!, 0);
    const peak = Math.max(0,...videos.map(p => p.views!));
    return {
      count:videos.length, complete:complete.length, interactions, matchedViews, peak, views,
      rate:matchedViews > 0 ? interactions * 1000 / matchedViews : null,
      share:views > 0 && videos.length > 1 ? peak * 100 / views : null
    };
  });

  homeMix = computed(() => {
    const posts = this.filteredContent();
    const formats = new Map<string, number>();
    for (const p of posts) {
      const format = p.format || 'Unclassified';
      formats.set(format, (formats.get(format) ?? 0) + 1);
    }
    const palette = ['#9862dc','#eb7947','#3fa991','#eab53f','#7091de','#d96394'];
    let offset = 0;
    const slices = [...formats].sort((a,b)=>b[1]-a[1]).map(([name,count],i) => {
      const start = offset;
      offset += count;
      const color = palette[i % palette.length];
      return {name,count,color,stop:color+' '+100*start/posts.length+'% '+100*offset/posts.length+'%'};
    });
    return {slices, fill:slices.length ? 'conic-gradient('+slices.map(s=>s.stop).join(',')+')' : '#9988b733'};
  });
  homeAccounts = computed(() => {
    const metric = this.chart().metric;
    const rows = this.accounts().map(account => {
      const posts = this.filteredContent().filter(p => p.accountId === account.id);
      const values = posts.flatMap(p => p[metric] == null ? [] : [p[metric]]);
      const total = values.length ? values.reduce((sum,value)=>sum+value,0) : null;
      return {account, total, count:posts.length, measured:values.length};
    });
    const max = Math.max(0,...rows.map(row=>row.total ?? 0));
    return rows.map(row=>({...row,percent:max && row.total != null ? row.total*100/max : 0}));
  });

  accountInsights = computed(() => {
    const posts = this.filteredContent();
    const metric = this.chart().metric;
    const dates = [...new Set(posts.map(p => p.publishedAt.slice(0,10)))].sort();
    const interval = dates.length > 1
      ? (Date.parse(dates[dates.length-1]) - Date.parse(dates[0])) / 86400000 / (dates.length-1) : null;
    const measured = posts.filter(p => p[metric] != null).sort((a,b) => b[metric]! - a[metric]!);
    const best = measured[0];
    const comparison = !best ? 'No measured ' + metric + ' in this range.'
      : measured.length === 1 ? 'Only one post has measured ' + metric + '. Use it as a starting point.'
      : best[metric] === measured[measured.length-1][metric] ? 'All measured posts have the same ' + metric + '. No standout yet.'
      : 'Highest ' + metric + ' among ' + measured.length + ' measured posts: ' + best[metric] +
        ' for ?' + (best.title || best.format) + '?. Older posts have had more time to accumulate results.';
    const format = this.selectedPlatform() === 'youtube' ? 'Short' : 'Reel';
    const next = !posts.length
      ? 'Try a ' + format + ' that solves one beginner problem. Open with the result, show one step and ask what needs explaining. Follow up with a common mistake.'
      : 'Keep the format of ?' + (best?.title || posts[0].title || posts[0].format) +
        '? and change only the opening question. Compare ' + (best ? metric : 'available responses') + ' after 48 hours per post.';
    return {days:dates.length, interval, comparison, next};
  });

  constructor(private readonly http: HttpClient) {
    this.readProviderRedirectResult();
    this.checkAuthentication();
  }

  avatar(a:SocialAccount) {
    return a.mode==='Demo' && a.externalId ? '/assets/'+a.externalId+'.svg' : a.profileImage;
  }
  artwork(c:ContentItem) {
    return this.accounts().some(a=>a.id===c.accountId && a.mode==='Demo') && c.externalId
      ? '/assets/'+c.externalId+'.svg' : c.thumbnail;
  }
  filteredContent = computed(() => {
    const platform = this.selectedPlatform();
    if (!platform) return this.content();
    return this.content().filter(item => item.platform.toLowerCase() === platform &&
      (this.selected() === 'all' || item.accountId === this.selected()));
  });

  expandedLibrary = signal<string[]>([]);
  library = computed(() => {
    const query=this.search().trim().toLowerCase();
    const posts = this.filteredContent().filter(p=>(!this.format() || p.format===this.format()) &&
      (p.title??'').toLowerCase().includes(query));
    const sort=this.sortBy();
    return this.accounts().filter(a=>!this.platformFilter() || a.platform.toLowerCase()===this.platformFilter())
      .filter(a => this.selected()==='all' || this.selected()===a.id)
      .map(account => {
        const ordered = posts.filter(p => p.accountId===account.id)
          .sort((a,b) => (sort==='date'?0:(b[sort]??-1)-(a[sort]??-1)) ||
            Date.parse(b.publishedAt)-Date.parse(a.publishedAt));
        const expanded = this.expandedLibrary().includes(account.id);
        return {account, count:ordered.length, expanded, posts:expanded ? ordered : ordered.slice(0,3)};
      });
  });
  toggleLibrary(id:string) {
    this.expandedLibrary.update(ids=>ids.includes(id) ? ids.filter(x=>x!==id) : [...ids,id]);
  }

  facts = signal<Evidence|null>(null);
  choices = signal<{choice:string;name:string;handle:string}[]>([]);
  daily = signal<Record<string,AiAnalysis>>({});
  selectedMood = signal<'positive' | 'neutral' | 'negative' | null>(null);
  commentSentiment = computed(() => {
    const reports = this.daily();
    const focused = this.nav() === 'Audience Intelligence';
    const rows = this.accounts().filter(a => !focused || a.id === this.selected()).map(account => {
      const data = focused ? this.aiAnalysis()?.audience : reports[account.id]?.audience;
      const valid = data && data.sample > 0 &&
        [data.sample,data.positive,data.neutral,data.negative].every(n => Number.isSafeInteger(n) && n >= 0) &&
        data.positive + data.neutral + data.negative === data.sample;
      return {account, data:valid ? data : null};
    });
    const total = rows.reduce((sum,row) => sum + (row.data?.sample ?? 0),0);
    const bands = (['positive','neutral','negative'] as const).map(key => {
      const count = rows.reduce((sum,row) => sum + (row.data?.[key] ?? 0),0);
      return {key,count,share:total ? count / total : 0};
    });
    const selected = this.selectedMood();
    const active = bands.find(b=>b.key === selected);
    const colors = ['#219871','#9283c1','#ed784e'];
    let offset = 0;
    const stops = bands.map((band,i) => {
      const start = offset;
      offset += band.share * 100;
      return colors[i] + ' ' + start + '% ' + offset + '%';
    });
    return {rows:rows.map(row => ({...row, matching:selected && row.data ? row.data[selected] : null})),
      total,bands,active,fill:'conic-gradient(' + stops.join(',') + ')',covered:rows.filter(row => row.data).length};
  });
  postFeedback = computed(() => {
    const feedback = this.aiAnalysis()?.per_item ?? {};
    const focus = this.selectedMood();
    return this.archive().filter(item => item.accountId === this.selected() && feedback[item.id]?.sample > 0)
      .map(item => ({item, sample:feedback[item.id], matches:focus ? feedback[item.id][focus] : feedback[item.id].sample}))
      .sort((a,b) => b.matches-a.matches);
  });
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
  competitors = signal<PublicChannel[]>([]);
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
  postLabel(title:string) {
    return title.replace(/^\s*#?\d{1,2}[^\w\s]+\s*/u,'').replace(/\s+\)/g,')').split('|')[0].trim() || title;
  }
  reportShare = computed(() => {
    const measured = this.archive().filter(p => p.views != null && p.views >= 0);
    const total = measured.reduce((sum,p)=>sum+p.views!,0);
    if (!total) return null;
    const top = measured.reduce((a,b)=>a.views!>=b.views! ? a : b);
    return {top, total, count: measured.length, share:100*top.views!/total};
  });
  trials = computed(()=> {
    const all = this.facts()?.experiments ?? [];
    const used = new Set(all.map(t=>t.postId));
    return all.map(t=>({...t, candidates:this.archive().filter(p=>
      !used.has(p.id) && Date.parse(p.publishedAt)>Date.parse(t.created))}));
  });
  recentTrials=computed(()=>{
    const review=this.facts()?.review;
    if(!review)return [];
    return this.trials().filter(t=>{
      const post=this.archive().find(p=>p.id===t.postId);
      return [t.created,post?.publishedAt].some(d=>d && Date.parse(d)>Date.parse(review.since) && Date.parse(d)<=Date.parse(review.until));
    });
  });
  private refreshTrials() {
    const revision = this.revision;
    this.http.get<Evidence>('/api/accounts/'+this.selected()+'/evidence').subscribe({
      next:data=>{if(revision===this.revision) this.facts.set(data);},
      error:()=>{if(revision===this.revision) this.notice.set('Could not refresh idea history.');}
    });
  }
  linkIdea(id:string,postId:string|null) {
    this.write('/api/accounts/'+this.selected()+'/evidence/ideas/'+id,{postId},()=>this.refreshTrials());
  }
  discovered = signal<{topic:string;channels:PublicChannel[]}|null>(null);
  finding = signal(false);
  peerMetric = signal<'posts'|'subscribers'|'views'|'likes'|'comments'>('subscribers');
  peerRows = computed(()=>{
    const pinned=this.competitors();
    const saved=new Set(pinned.map(p=>p.channelId));
    const matches=(this.discovered()?.channels??[]).filter(p=>!saved.has(p.channelId)).slice(0,5);
    const key=this.peerMetric();
    const rows=[...pinned,...matches].sort((a,b)=>(b[key]??-1)-(a[key]??-1));
    const high=rows[0]?.[key]??0;
    return rows.map(row=>({...row,watched:saved.has(row.channelId),width:high?100*(row[key]??0)/high:0}));
  });
  trendPlatform=signal<'youtube'|'instagram'>('youtube');
  hasLive= computed(()=>this.accounts().some(a=>a.mode==='Live'));
  instagramAccess=computed(()=>this.accounts().find(a=>a.mode==='Live' && a.platform.toLowerCase()==='instagram'));
  switchTrend(platform:'youtube'|'instagram'){
    ++this.trendRequest;
    this.trendPlatform.set(platform);
    this.trendError.set('');
    this.trendLoading.set(false);
    this.tag.set('');
    this.tagPosts.set([]);
    if(platform==='youtube' && this.hasLive())this.loadTrends();
  }
  trend = signal<RegionChart|null>(null);
  trendLoading = signal(false);
  trendError = signal('');
  tagPosts = signal<{title:string;url:string;likes:number|null;comments:number|null}[]>([]);
  tag = signal('');
  private trendRequest=0;
  loadTrends(country='') {
    const seq=++this.trendRequest;
    this.trendLoading.set(true);
    this.trendError.set('');
    this.tagPosts.set([]);
    this.tag.set('');
    const key='cp-region-'+this.authenticatedUser()?.id;
    const region=country || localStorage.getItem(key) || '';
    const query=new URLSearchParams();
    if(region) query.set('country',region);
    this.http.get<RegionChart>('/api/trending'+(region?'?'+query:'')).subscribe({
      next:data=>{
        if(seq!==this.trendRequest)return;
        this.trend.set(data);
        if(country) localStorage.setItem(key,country);
        this.trendLoading.set(false);
      },error:err=>{
        if(seq!==this.trendRequest)return;
        if(err.status===400 && region){localStorage.removeItem(key);this.loadTrends();return;}
        this.trendError.set('Country charts unavailable. Check your YouTube API configuration and quota.');
        this.trendLoading.set(false);
      }
    });
  }
  countryTag = computed(()=>{
    const data=this.trend();
    return data?.regions.find(r=>r.code===data.code)?.name.replace(/[^\p{L}\p{N}]/gu,'')??'';
  });
  searchTag(raw:string) {
    const access=this.instagramAccess();
    if(!access)return;
    const tag=raw.trim().replace(/^#/,'');
    if(!/^[\p{L}\p{N}_]{1,45}$/u.test(tag)) {this.trendError.set('Enter a single hashtag.');return;}
    const seq=++this.trendRequest;
    this.tag.set(tag);
    this.tagPosts.set([]);
    this.trendLoading.set(true);
    this.trendError.set('');
    this.http.get<ReturnType<typeof this.tagPosts>>('/api/accounts/'+access.id+'/hashtag?tag='+encodeURIComponent(tag)).subscribe({
      next:rows=>{if(seq===this.trendRequest){this.tagPosts.set(rows);this.trendLoading.set(false);}},
      error:()=>{if(seq===this.trendRequest){this.trendError.set('Instagram top posts unavailable. Meta public content access is required.');this.trendLoading.set(false);}}
    });
  }
  homeHighlight=computed(()=>{
    const posts=this.filteredContent();
    const groups=this.accounts().map(account=>{
      const measured=posts.filter(p=>p.accountId===account.id && p.views!=null);
      const total=measured.reduce((sum,p)=>sum+p.views!,0);
      const best=measured.reduce((max,p)=>Math.max(max,p.views!),0);
      return {account,total,best,count:measured.length,share:total?100*best/total:0};
    });
    return groups.filter(g=>g.count>=2 && g.total>0 && g.best>g.total/g.count)
      .sort((a,b)=>b.total-a.total)[0]??null;
  });
  opportunity=computed(()=>{
    for(const account of this.accounts()){
      if(this.selectedAccount() && this.selected()!==account.id)continue;
      const brief=this.selectedAccount()?this.aiAnalysis():this.daily()[account.id];
      const idea=brief?.recommendations?.find(r=>!/watchlist|competitor/i.test(r.title+' '+r.evidence+' '+r.action));
      if(idea)return {account,idea};
    }
    return null;
  });
  progress = signal(0);
  readonly stages=['Evidence','Performance','Feedback','Context','Suggestions','Validation'];
  search=signal('');
  format=signal('');
  platformFilter=signal('');
  sortBy=signal<'date'|'views'|'comments'>('date');
  formats=computed(()=>[...new Set(this.filteredContent().map(p=>p.format))]);
  compared=signal<ContentItem[]>([]);
  picked(p:ContentItem){return this.compared().some(x=>x.id===p.id)}
  compare(p:ContentItem){
    this.compared.update(items=>items.some(x=>x.id===p.id)?items.filter(x=>x.id!==p.id):[...items,p].slice(-2));
  }
  original(p:ContentItem){
    if(this.isDemo() || !p.externalId)return null;
    return p.platform.toLowerCase()==='youtube' ? 'https://www.youtube.com/watch?v='+encodeURIComponent(p.externalId)
      : '/api/accounts/'+p.accountId+'/original/'+p.id;
  }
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
    this.chosenMetric.set(null);
    this.expandedLibrary.set([]);
    this.compared.set([]);
    this.format.set('');
    this.platformFilter.set('');
    this.search.set('');
    this.sortBy.set('date');
    this.trendRequest++;
    this.trend.set(null);
    this.tagPosts.set([]);
    this.trendError.set('');
    this.trendLoading.set(false);
    this.finding.set(false);
    this.peerMetric.set('subscribers');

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
    this.discovered.set(null);
    this.watchMessage.set('');
    this.facts.set(null);
    this.aiError.set('');
    this.detailError.set('');
    this.selectedMood.set(null);
    this.daily.set({});
    if(this.nav()==='Trending'){
      this.http.get<SocialAccount[]>('/api/accounts').subscribe({
        next:accounts=>{
          if(revision!==this.revision)return;
          this.accounts.set(accounts);
          this.loading.set(false);
          this.switchTrend(this.trendPlatform());
        },
        error:()=>{if(revision===this.revision){this.loading.set(false);this.error.set('Could not load connected platforms.');}}
      });
      return;
    }
    if (this.selectedAccount()?.mode === 'Live') {
      this.http.get<Evidence>('/api/accounts/' + accountId + '/evidence').subscribe({
        next: data => { if (revision===this.revision) this.facts.set(data); },
        error: () => { if (revision===this.revision) this.notice.set('Account history is unavailable.'); }
      });
      this.http.get<AiAnalysis | null>('/api/accounts/' + accountId + '/briefing').subscribe(result => {
        if (revision === this.revision && !this.aiAnalysis()) this.aiAnalysis.set(result);
      });
      if (this.nav()==='Competitors') {
        const base='/api/accounts/'+accountId+'/competitors';
        this.finding.set(true);
        this.http.get<PublicChannel[]>(base).subscribe({
          next:rows=>{if(revision===this.revision)this.competitors.set(rows);},
          error:()=>{if(revision===this.revision)this.watchMessage.set('Tracked channels unavailable.');}
        });
        this.http.get<ReturnType<typeof this.discovered>>(base+'/suggestions')
          .pipe(catchError(()=>of(null))).subscribe(data=>{
            if(revision===this.revision){this.discovered.set(data);this.finding.set(false);}
          });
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
          this.updateVisits(result.directory);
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
        if (failure.status === 401) this.finishLogout();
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

  instagramReady=computed(()=>!this.providerStatusLoading() && !this.providerStatusError() &&
    !!this.providerStatus().instagramConfigured && !this.providerStatus().instagramHostMismatch);
  private loadProviderStatus() {
    this.providerStatusLoading.set(true);
    this.providerStatusError.set('');
    this.http.get<ProviderStatus>(`${this.apiBase}/api/providers/status`).subscribe({
      next: status => {
        this.providerStatus.set(status);
        this.providerStatusLoading.set(false);
      },
      error: () => {
        this.providerStatusError.set('Connection status could not be checked. Retry after the API is available.');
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
      const messages: Record<string,string> = {
        'account-limit': 'Two accounts per platform allowed. Disconnect one and retry.',
        'authorization-denied': 'Provider authorization was cancelled or denied.',
        'invalid-oauth-state': 'The connection request is invalid. Start again from Connected Accounts.',
        'cross-user-oauth': 'Sign in on the same website and browser where you started connecting.',
        'oauth-state-expired': 'Connection timed out. Try again within ten minutes.',
        'oauth-state-replayed': 'This link has already been used. Start a fresh connection.',
        'select-one-instagram': 'Share one professional Instagram profile at a time. Reconnect to add a second profile.',
        'meta-exchange': 'Facebook code exchange failed. Check the Facebook app secret and exact website redirect.',
        'meta-extension': 'Facebook could not extend the user access grant. Check the app credentials and user token configuration.',
        'meta-permissions': 'Facebook grant verification failed. Check the app credentials and retry with a fresh login.',
        'meta-missing-instagram': 'Facebook did not grant instagram_basic. Add it to your business login configuration and reconnect.',
        'meta-assigned-accounts': 'Meta could not list assigned Instagram accounts. Check Instagram asset access in Unified Login.',
        'meta-no-account': 'No Instagram account was shared. Select a professional Instagram profile during Unified Login.',
        'meta-profile': 'Instagram profile lookup failed. Check instagram_basic and the selected Instagram profile.',
        'meta-storage': 'The profile was read but could not be saved locally.'
      };
      const code = query.get('metaCode') ?? '';
      this.notice.set((messages[error] ?? 'Account connection failed. Check provider setup and try again.')
        + (/^[1-9][0-9]{0,8}$/.test(code) ? ' Meta error ' + code + '.' : ''));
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
    this.setAuthMode('login');
    this.authEmail.set('');
    this.authDisplayName.set('');
    this.authPassword.set('');
    this.confirmation.set('');
    this.competitors.set([]);
    this.watchMessage.set('');
    this.mobileNavOpen.set(false);
    ++this.revision;
    this.selected.set('all');
    this.chosenMetric.set(null);
    this.archive.set([]);
    this.selectedContent.set(null);
    this.aiAnalysis.set(null);
    this.visitMessage.set('');
    this.visitRows.set({});
    this.baseline.clear();
    this.reachInputs.set({});
    this.authenticatedUser.set(null);
    this.facts.set(null);
    this.selectedMood.set(null);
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
    const params = new URLSearchParams(this.dateRange() ? this.chartWindow() : {});
    if (this.selected() !== 'all') params.set('accountId', this.selected());
    else if (this.nav() === 'Instagram') params.set('platform', 'Instagram');
    else if (this.nav() === 'YouTube') params.set('platform', 'YouTube');
    return params.toString();
  }

  selectAccount(id: string, target = "Overview") {
    if (this.selected() !== id && target !== 'Content Library') this.dateRange.set(0);
    this.selected.set(id);
    this.nav.set(target);
    this.loadDashboard();
  }

  setNav(value: string) {
    const platformPage = value === 'Instagram' || value === 'YouTube';
    if(value==='Trending'){
      if(this.nav()!=='Trending')this.trendPlatform.set(this.selectedPlatform()==='instagram'?'instagram':'youtube');
      this.selected.set('all');
    } else if (platformPage || (['Competitors','Reports','Audience Intelligence'].includes(value) && !this.selectedAccount())) {
      const platform = platformPage ? value.toLowerCase() : this.selectedPlatform();
      const account = this.accounts().find(a => !platform || a.platform.toLowerCase() === platform);
      if (account) {
        if (this.selected() !== account.id) this.dateRange.set(0);
        this.selected.set(account.id);
        if (platformPage) value = 'Overview';
      } else if (platformPage) this.selected.set('all');
    } else if (value === 'Overview' || value === 'Content Library') {
      this.selected.set('all');
      this.dateRange.set(0);
    }
    this.nav.set(value);
    this.mobileNavOpen.set(false);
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
    const accountId = this.selected();
    this.progress.set(0);
    this.aiLoading.set(true);
    this.aiError.set('');
    this.http.get<{ requestToken: string }>('/api/auth/csrf', { withCredentials: true }).subscribe({
      next: csrf => {
        if(revision!==this.revision)return;
        const requestId=crypto.randomUUID();
        const poll=timer(350,650).pipe(exhaustMap(()=>this.http.get<number>('/api/analysis-progress/'+requestId)
          .pipe(catchError(()=>of(0))))).subscribe(step=>{
            if(revision===this.revision)this.progress.set(Math.max(step,this.progress()));
          });
        this.http.post<AiAnalysis>('/api/accounts/'+encodeURIComponent(accountId)+'/intelligence?requestId='+requestId,{},{
          headers:new HttpHeaders({'X-CSRF-TOKEN':csrf.requestToken}),withCredentials:true
        }).pipe(finalize(()=>poll.unsubscribe())).subscribe({
        next: result => {
          if (revision !== this.revision) return;
          this.aiAnalysis.set(result);
          if (this.selectedAccount()?.mode==='Live') this.refreshTrials();
          this.aiLoading.set(false);
        },
        error: (error: HttpErrorResponse) => {
          if (revision !== this.revision) return;
          this.aiLoading.set(false);
          if (error.status === 429) { this.aiError.set('Please allow 10 minutes between analyses for this account.'); return; }
          this.aiError.set('AI analysis could not be completed. Confirm Gemini or deterministic AI provider configuration.');
        }
      }); },
      error: () => {
        if(revision!==this.revision)return;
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
