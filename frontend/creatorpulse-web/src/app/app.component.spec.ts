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
      } else if (request.request.url.endsWith('/api/content')) {
        request.flush([]);
      } else if (request.request.url.includes('/api/metrics/history')) {
        request.flush({ metric: 'Published content reach', points: [] });
      } else {
        request.flush({ summary: 'No content evidence', recommendations: [], emergingTopics: [], sentiment: [] });
      }
    });
    return fixture;
  }

  it('loads dashboard data through the backend API', () => {
    const fixture = createComponent();
    expect(fixture.componentInstance.authenticatedUser()?.displayName).toBe('Demo Creator');
    expect(fixture.componentInstance.providerStatus().youTubeConfigured).toBe(true);
    expect(fixture.componentInstance.loading()).toBe(false);
    expect(fixture.componentInstance.error()).toBe('');
  });

  it('shows an enabled YouTube connection action in the YouTube section when OAuth is configured', () => {
    const fixture = createComponent();
    fixture.componentInstance.setNav('YouTube');
    http.expectOne('/api/accounts').flush([]);
    http.match(r => r.url.includes('fromDate=')).forEach(request => {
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
