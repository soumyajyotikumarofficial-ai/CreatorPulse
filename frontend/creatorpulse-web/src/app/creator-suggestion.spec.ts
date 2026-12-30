import { describe, expect, it } from 'vitest';
import { creatorSuggestion } from './creator-suggestion';

describe('account creator suggestions', () => {
  it('uses the appropriate platform leader when no content has synced', () => {
    expect(creatorSuggestion('youtube', [], '')?.url).toContain('youtube.com/@MrBeast');
    expect(creatorSuggestion('instagram', [], '')?.url).toContain('instagram.com/cristiano');
  });
  it('matches repeated topics and excludes the account itself', () => {
    const posts = [{title:'Cooking dinner',topics:[]},{title:'Another recipe',topics:['travel']}];
    expect(creatorSuggestion('youtube',posts,'')?.handle).toBe('JoshuaWeissman');
    expect(creatorSuggestion('instagram',posts,'@joshuaweissman')?.handle).toBe('theblondeabroad');
    expect(creatorSuggestion('instagram',posts,'')?.url).toContain('instagram.com/');
  });
});
