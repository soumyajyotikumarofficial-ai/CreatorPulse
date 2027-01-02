import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { AppComponent } from './app.component';

describe('AppComponent', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [AppComponent],
      providers: [provideHttpClient(withXhr()), provideHttpClientTesting()]
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function createComponent() {
    const fixture = TestBed.createComponent(AppComponent);
    const authRequests = http.match(request => request.url.includes('/api/auth/'));
    expect(authRequests).toHaveLength(2);
    authRequests.forEach(request => {
      if (request.request.url.endsWith('/api/auth/options')) {
        request.flush({ demoLoginEnabled: true, googleLoginEnabled: false });
      } else {
        request.flush({ id: 'demo-user', email: 'demo@creatorpulse.local', displayName: 'Demo Creator' });
      }
    });

    const initialRequests = http.match(request => request.url.includes('/api/') && !request.url.includes('/api/auth/'));
    expect(initialRequests).toHaveLength(6);
    initialRequests.forEach(request => {
      if (request.request.url.endsWith('/api/accounts')) request.flush([]);
      else if (request.request.url.endsWith('/api/providers/status')) {
        request.flush({ youTubeConfigured: true });
      } else if (request.request.url.includes('/api/dashboard') || request.request.url.includes('/dashboard')) {
        request.flush({ accounts: [], totalInstagramFollowers: 0, totalYouTubeSubscribers: 0 });
      } else if (request.request.url.includes('/api/content?')) {
        request.flush([]);
      } else if (request.request.url.includes('/api/metrics/history')) {
        request.flush({ metric: 'Published content reach', points: [] });
      } else {
        request.flush({ summary: 'No content evidence', recommendations: [], emergingTopics: [], sentiment: [] });
      }
    });
    return fixture;
  }

  it('groups the latest three posts per account and keeps empty accounts visible', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    app.accounts.set(['a','b','c'].map(id=>({id,name:id,platform:'YouTube',mode:'Live',
      handle:id,profileImage:'',followers:null,status:'Connected'})));
    app.content.set([2,1,5,3,4].map(day=>({id:String(day),accountId:day===5?'b':'a',title:'Post '+day,
      platform:'YouTube',format:'Video',publishedAt:'2026-12-0'+day,thumbnail:'',views:0,likes:null,
      comments:null,reach:null,engagementRate:null,topics:[]})));
    app.nav.set('Content Library');
    fixture.detectChanges();
    expect(app.library().map(g=>g.posts.map(p=>p.id))).toEqual([['4','3','2'],['5'],[]]);
    expect(fixture.nativeElement.querySelectorAll('.library-group')).toHaveLength(3);
    expect(fixture.nativeElement.textContent).toContain('No posts synced');
    fixture.nativeElement.querySelector('.library-heading button').click();
    expect(app.library()[0].posts).toHaveLength(4);
    app.selected.set('b');
    expect(app.library().map(g=>g.account.id)).toEqual(['b']);
  });

  it('loads dashboard data through the backend API', () => {
    const fixture = createComponent();
    expect(fixture.componentInstance.authenticatedUser()?.displayName).toBe('Demo Creator');
    expect(fixture.componentInstance.providerStatus().youTubeConfigured).toBe(true);
    expect(fixture.componentInstance.loading()).toBe(false);
    expect(fixture.componentInstance.error()).toBe('');
  });

  it('shows all synced dates, measured totals and account briefings on Home', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    const account = {id:'a',name:'Creator',handle:'@creator',platform:'YouTube',profileImage:'',
      followers:null,status:'Connected',mode:'Live'};
    app.accounts.set([account,{...account,id:'b',name:'Second'}]);
    app.content.set([{id:'x',accountId:'a',platform:'YouTube',title:'Clip',format:'Video',thumbnail:'',
      publishedAt:'2021-09-22',views:80,likes:0,comments:null,reach:null,engagementRate:null,topics:[]}]);
    app.daily.set({a:{summary:'One video reviewed',provider:'local',recommendations:[],limitations:[]}});
    fixture.detectChanges();
    expect(app.dateRange()).toBe(0);
    expect(app.homeMix().slices[0].count).toBe(1);
    expect(app.homeAccounts().map(row=>row.total)).toEqual([80,null]);
    expect(fixture.nativeElement.querySelector('.home-report').textContent).toContain('80');
    expect(fixture.nativeElement.querySelector('.home-ai').textContent).toContain('Opportunity radar');
  });

  it('weights sentiment by sampled comments and excludes inconsistent or missing results', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    app.accounts.set(['a','b','c','d'].map(id=>({id,name:id,handle:id,platform:'YouTube',
      profileImage:'',followers:null,status:'Connected',mode:'Live'})));
    const report = (sample:number,positive:number,negative:number) => ({
      provider:'local',summary:'Sample',recommendations:[],limitations:[],
      audience:{sample,positive,negative,neutral:0,requests:0,recurring:null,repeated:0,
        standout:{excerpt:'How did you film this?',reason:'Question',occurrences:1},
        review:[{excerpt:'Visit my channel today',reason:'Repeated text',occurrences:3}],
        from:null,through:null,questions:[],topics:[]}
    });
    app.daily.set({a:report(9,9,0),b:report(1,0,1),c:report(2,8,0)});
    fixture.detectChanges();
    expect(app.commentSentiment().total).toBe(10);
    expect(app.commentSentiment().covered).toBe(2);
    expect(fixture.nativeElement.querySelectorAll('.account-mood')).toHaveLength(4);
    expect(fixture.nativeElement.querySelector('.comment-picks')).toBeNull();
    app.selected.set('a');
    app.nav.set('Audience Intelligence');
    app.aiAnalysis.set(report(1,1,0));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.comment-picks').textContent).toContain('How did you film this?');
    expect(fixture.nativeElement.querySelector('.review-pick').textContent).toContain('not proof');
    expect(fixture.nativeElement.querySelector('.sentiment-panel').textContent).toContain('Only one comment');
    fixture.nativeElement.querySelector('.sentiment-key button').click();
    fixture.detectChanges();
    expect(app.commentSentiment().active?.count).toBe(1);
    expect(fixture.nativeElement.querySelector('.mood-account').textContent).toContain('1 of 1 positive');
    fixture.nativeElement.querySelector('.mood-ring').click();
    expect(app.selectedMood()).toBeNull();
    app.aiAnalysis.set(null);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.sentiment-panel').textContent).toContain('Sentiment unavailable');
  });

  it('renders a single zero, explains missing reach and plots available views separately', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    const post = {id:'one',accountId:'a',platform:'youtube',title:'Clip',format:'Video',
      publishedAt:app.chartWindow().throughDate,thumbnail:'',views:8,likes:null,comments:null,
      reach:0,engagementRate:null,topics:[]};
    app.content.set([post]);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.bar-row')).toHaveLength(1);
    expect(app.chart().points[0].value).toBe(0);
    expect(app.reachExplanation()).toContain('reported zero');
    app.content.set([{...post,reach:null}]);
    expect(app.chart().metric).toBe('views');
    expect(app.reachExplanation()).toContain('Reach unavailable');
    app.content.set([]);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.empty-bars')).toBeTruthy();
    expect(app.chart().points).toHaveLength(0);
    app.dateRange.set(730);
    expect(Date.parse(app.chartWindow().throughDate)-Date.parse(app.chartWindow().fromDate)).toBe(729*86400000);
  });

  it('opens competitors directly for the selected platform with no saved channels', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    const account = {id:'a',name:'Creator',handle:'@creator',platform:'YouTube',profileImage:'',
      followers:null,status:'Connected',mode:'Live'};
    app.accounts.set([{...account,id:'b',platform:'Instagram'},account]);
    app.nav.set('YouTube');
    app.setNav('Competitors');
    expect(app.selected()).toBe('a');
    http.expectOne('/api/accounts/a/competitors').flush([]);
    http.expectOne('/api/accounts/a/competitors/suggestions').flush({topic:'',channels:Array.from({length:5},(_,i)=>({
      name:'MrBeast',channelId:'example'+i,subscribers:null,updated:'2026-12-01'}))});
    http.match(() => true).forEach(r => {
      const url = r.request.url;
      r.flush(url === '/api/accounts' ? [account] : url.includes('history') ? {points:[]} :
        url.includes('content') ? [] : url.includes('briefing') ? null : {});
    });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelectorAll('.peer').length).toBe(5);
    expect(fixture.nativeElement.textContent).toContain('MrBeast');
  });

  it('uses only measured posts from one account in the Home highlight',()=>{
    const fixture=createComponent();
    const app=fixture.componentInstance;
    const account={id:'a',name:'Channel',handle:'channel',platform:'YouTube',mode:'Live',profileImage:'',followers:null,status:'Connected'};
    app.accounts.set([account,{...account,id:'b'}]);
    const post={id:'1',accountId:'a',platform:'YouTube',title:'Clip',format:'Video',thumbnail:'',
      publishedAt:'2026-02-10',views:80,likes:null,comments:null,reach:null,engagementRate:null,topics:[]};
    app.content.set([post,{...post,id:'2',views:20},{...post,id:'3',views:null},{...post,id:'4',accountId:'b',views:500}]);
    fixture.detectChanges();
    expect(app.homeHighlight()?.count).toBe(2);
    expect(fixture.nativeElement.querySelector('.compact-brief h2').textContent).toContain('80%');
    app.content.set([post]);
    expect(app.homeHighlight()).toBeNull();
  });

  it('shows evidence in place of the previous suggestion during analysis',()=>{
    const fixture=createComponent();
    const app=fixture.componentInstance;
    app.accounts.set([{id:'a',platform:'YouTube',mode:'Live',name:'Channel',handle:'@test',followers:0,status:'Connected',profileImage:''}]);
    app.selected.set('a');
    app.nav.set('Reports');
    app.aiAnalysis.set({provider:'test',limitations:[],summary:'',recommendations:[{title:'Earlier suggestion',priority:'high',action:'Example',evidence:'Sample'}]});
    app.aiLoading.set(true);
    fixture.detectChanges();
    const area=fixture.nativeElement.querySelector('.idea-copy');
    expect(area.querySelector('.analysis-flow')).toBeTruthy();
    expect(area.textContent).not.toContain('Earlier suggestion');
    expect(area.textContent).not.toContain('reported comments');
    app.aiLoading.set(false);
    fixture.detectChanges();
    expect(area.textContent).toContain('Earlier suggestion');
  });

  it('switches Trending by platform without selecting a channel or tinting Home',()=>{
    const fixture=createComponent();
    const app=fixture.componentInstance;
    const profile={id:'ig',name:'Creator',handle:'@creator',platform:'Instagram',profileImage:'',
      followers:null,status:'Connected',mode:'Live'};
    app.setNav('Trending');
    http.expectOne('/api/accounts').flush([profile]);
    http.expectOne('/api/trending').flush({regions:[],code:null});
    fixture.detectChanges();
    const root=fixture.nativeElement;
    expect(root.querySelector('.account-picker')).toBeNull();
    expect(root.querySelector('.shell').dataset.platform).toBe('youtube');
    root.querySelectorAll('.platform-tabs button')[1].click();
    fixture.detectChanges();
    expect(app.selected()).toBe('all');
    expect(root.querySelector('.shell').dataset.platform).toBe('instagram');
    app.nav.set('Overview');
    fixture.detectChanges();
    expect(root.querySelector('.shell').hasAttribute('data-platform')).toBe(false);
  });

  it('limits Instagram comparison to follower and post totals', () => {
    const fixture=createComponent();
    const app=fixture.componentInstance;
    const account={id:'ig',name:'Creator',handle:'@creator',platform:'Instagram',profileImage:'',
      followers:null,status:'Connected',mode:'Live'};
    app.accounts.set([account]);
    app.selected.set('ig');
    app.nav.set('Competitors');
    app.loading.set(false);
    app.discovered.set({topic:'Curated profiles',channels:Array.from({length:5},(_,i)=>({
      channelId:'creator'+i,name:'creator'+i,image:'',subscribers:null,updated:'',posts:i,likes:100
    }))});
    fixture.detectChanges();
    const table=fixture.nativeElement.querySelector('.discovery');
    expect(table.querySelectorAll('.peer').length).toBe(5);
    expect(table.textContent).toContain('Followers');
    expect(table.textContent).toContain('0Posts');
    expect(table.textContent).not.toMatch(/Likes|Latest post|Comments|Views/);
    app.peerMetric.set('posts');
    expect(app.peerRows()[0].posts).toBe(4);
  });

  it('isolates the account chart and calculates medians from measured values only', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    app.accounts.set([{id:'a',name:'Creator',handle:'@creator',platform:'YouTube',profileImage:'',
      followers:null,status:'Connected',mode:'Live'}]);
    app.selected.set('a');
    const post = {id:'x',accountId:'a',platform:'YouTube',title:'Clip',format:'Video',thumbnail:'',
      publishedAt:app.chartWindow().throughDate,views:8,likes:0,comments:null,reach:null,engagementRate:null,topics:[]};
    app.content.set([post,{...post,id:'y',views:4},{...post,id:'z',views:null},{...post,accountId:'b',views:90}]);
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('Account analysis');
    expect(app.chart().points[0].value).toBe(12);
    expect(app.metricStats().find(s => s.metric==='views')?.median).toBe(6);
    expect(app.modeledReach()).toBeNull();
    expect(fixture.nativeElement.querySelector('.reach-result')).toBeNull();
    expect(app.displayedStats().some(s=>s.metric==='reach')).toBe(false);
    app.editReach('frequency','2');
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.reach-result').textContent).toContain('Estimated reach');
    expect(app.modeledReach()).toBe(6);
    app.editReach('people','0');
    app.editReach('from','2025-02-01');
    app.editReach('to','2025-01-01');
    expect(app.studioReach()).toBeNull();
    app.editReach('to','2025-02-02');
    expect(app.studioReach()?.count).toBe(0);
    expect(app.reachCard()?.value).toBe(0);
    app.selected.set('b');
    expect(app.reachInput()).toEqual({});
    app.selected.set('a');
    app.clearReach();
    expect(app.reachCard()).toBeNull();
    expect(app.modeledReach()).toBeNull();
    expect(app.videoAnalysis().rate).toBeNull();
    app.content.set([{...post,comments:1},{...post,id:'y',views:4,likes:2,comments:0},
      {...post,id:'z',views:null,likes:900,comments:3}]);
    expect(app.videoAnalysis().rate).toBe(250);
    expect(app.videoAnalysis().share).toBeCloseTo(66.67, 2);
    app.content.set([post]);
    app.chosenMetric.set('likes');
    expect(app.chart().points[0].value).toBe(0);
    app.chosenMetric.set('reach');
    expect(app.chart().points).toHaveLength(0);
  });

  it('keeps platform metrics separate and focuses the report on one experiment', () => {
    const fixture = createComponent();
    const app = fixture.componentInstance;
    for (const [platform, hidden] of [['Instagram', 'YouTube subscribers'], ['YouTube', 'Instagram followers']]) {
      app.nav.set(platform);
      fixture.detectChanges();
      expect(fixture.nativeElement.textContent).not.toContain(hidden);
    }
    app.accounts.set([{id:'sample', name:'Creator', handle:'@creator', platform:'Instagram',
      profileImage:'', followers:null, status:'Connected', mode:'Live'}]);
    app.selected.set('sample');
    app.nav.set('Reports');
    app.aiAnalysis.set({provider:'local',summary:'Sample',limitations:[],recommendations:[
      {title:'Try a walkthrough',action:'Explain the first step',evidence:'One post',priority:'Exploratory'},
      {title:'Another angle',action:'Compare approaches',evidence:'One post',priority:'Exploratory'}
    ]});
    fixture.detectChanges();
    const text = fixture.nativeElement.textContent;
    expect(text).toContain('Daily report');
    expect(fixture.nativeElement.querySelector('.idea-copy h4').textContent).toContain('Try a walkthrough');
    expect(fixture.nativeElement.querySelector('.idea-stage').textContent).toContain('View share unavailable');
    expect(fixture.nativeElement.querySelector('.idea-fold').open).toBe(false);
    expect(fixture.nativeElement.querySelector('.idea-fold').textContent).toContain('Another angle');
    expect(text).not.toContain('cristiano');
  });

  it('shows an enabled YouTube connection action in the YouTube section when OAuth is configured', () => {
    const fixture = createComponent();
    fixture.componentInstance.setNav('YouTube');
    http.expectOne('/api/accounts').flush([]);
    const platformRequests = http.match(r => r.url.includes('platform=YouTube'));
    expect(platformRequests).toHaveLength(4);
    platformRequests.forEach(request => {
      const url = request.request.url;
      request.flush(url.includes('/api/content') ? [] :
        url.includes('/metrics/history') ? {metric:'Reach', points:[]} :
        url.includes('/reports/daily') ? {summary:'', recommendations:[], sentiment:[], emergingTopics:[]} :
        {accounts:[]});
    });
    expect(fixture.componentInstance.loading()).toBe(false);
    fixture.detectChanges();

    const button = fixture.nativeElement.querySelector('.content-panel button.brief-action') as HTMLButtonElement;
    expect(button.textContent).toContain('Connect YouTube with Google');
    expect(button.disabled).toBe(false);
  });

  it('reloads backend data with the selected date window', () => {
    const fixture = createComponent();
    fixture.componentInstance.setDateRange(7);
    http.expectOne('/api/accounts').flush([]);

    const requests = http.match(request => request.url.includes('/api/') && !request.url.includes('/api/auth/'));
    expect(requests).toHaveLength(4);
    expect(requests.every(request => request.request.urlWithParams.includes('fromDate='))).toBe(true);
    requests.forEach(request => request.flush(
      request.request.url.endsWith('/api/content') ? [] :
        request.request.url.includes('/api/metrics/history') ? { metric: 'Published content reach', points: [] } :
          request.request.url.includes('/api/reports/daily') ? { summary: '', recommendations: [], emergingTopics: [], sentiment: [] } :
            { accounts: [], totalInstagramFollowers: 0, totalYouTubeSubscribers: 0 }
    ));
  });

  it('loads a content detail by id instead of relying on the list item', () => {
    const fixture = createComponent();
    fixture.componentInstance.openContent({
      id: 'ig-1',
      accountId: 'ig-arjun',
      platform: 'instagram',
      title: 'Preview',
      format: 'Reel',
      thumbnail: '',
      publishedAt: '2026-12-12',
      views: null,
      likes: null,
      comments: null,
      reach: null,
      engagementRate: null,
      topics: []
    });
    const request = http.expectOne(request => request.url.endsWith('/api/content/ig-1'));
    request.flush({ id: 'ig-1', title: 'Loaded detail', platform: 'instagram' });
    expect(fixture.componentInstance.selectedContent()?.title).toBe('Loaded detail');
  });
});
