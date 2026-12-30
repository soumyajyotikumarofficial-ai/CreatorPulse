const examples = [
  ['recipe recipes food cooking baking kitchen chef dinner cake', 'JoshuaWeissman', 'joshuaweissman', 'Show the finished dish before explaining one tricky step.'],
  ['fitness workout gym yoga training exercise running', 'ChloeTing', 'chloe_t', 'Demonstrate a beginner variation alongside the full movement.'],
  ['tech iphone android smartphone laptop gadgets phone review', 'mkbhd', 'mkbhd', 'Test one feature in an everyday situation.'],
  ['coding python javascript programming developer software tutorial code', 'Fireship', 'codewithharry', 'Show the working example before explaining the code.'],
  ['travel trip vlog vacation tour adventure exploring', 'KaraandNate', 'theblondeabroad', 'Frame a trip around one decision a visitor has to make.'],
  ['gaming game gameplay minecraft fortnite roblox gamer', 'DanTDM', 'ninja', 'Set one challenge and show the decisive moment.'],
  ['beauty makeup fashion skincare style outfits', 'NikkieTutorials', 'nikkietutorials', 'Compare two approaches under the same lighting.'],
  ['music guitar song singing cover piano remix', 'KurtHugoSchneider', 'kurtschneider', 'Play the finished arrangement before isolating one layer.'],
  ['photography camera editing video filmmaking cinematic portrait', 'PeterMcKinnon', 'petermckinnon', 'Pair a finished shot with a quick behind-the-scenes breakdown.'],
  ['art drawing painting sketch illustration design', 'Jazza', 'jazzastudios', 'Reveal the finished work and rewind to one creative decision.'],
  ['football soccer goal goals match sports', 'freekickerz', 'cristiano', 'Demonstrate one drill and show how you measure progress.'],
  ['finance investing money savings budget business', 'nischa', 'financewithsharan', 'Use a fictional example to explain one concept.'],
  ['science education learning math experiment physics', 'veritasium', 'markrober', 'Ask viewers to predict an outcome before showing it.'],
  ['comedy funny humor memes skit prank', 'kingbach', 'kingbach', 'Introduce the situation in a single shot and test a shorter setup.']
];

export function creatorSuggestion(platform: string | null, posts: {title:string;topics:string[]}[], ownHandle: string) {
  if (platform !== 'youtube' && platform !== 'instagram') return null;
  const yt = platform === 'youtube';
  const profile = yt ? 'https://www.youtube.com/@' : 'https://www.instagram.com/';
  const own = ownHandle.replace(/^@/, '').toLowerCase();
  const words = posts.map(p => new Set([p.title, ...(p.topics ?? [])].join(' ').toLowerCase().match(/[\p{L}\p{N}]+/gu)));
  const candidates = examples.map(([keys,youtube,instagram,action]) => {
    const terms = keys.split(' ');
    const matched = words.map(set => terms.find(t => set.has(t))).filter(Boolean);
    return {handle: yt ? youtube : instagram, action, matched};
  }).filter(c => c.matched.length && c.handle.toLowerCase() !== own)
    .sort((a,b) => b.matched.length - a.matched.length);
  const best = candidates[0];
  if (best) return {
    handle: best.handle, url: profile + best.handle, action: best.action,
    reason: 'Curated match from synced titles and tags containing “' + best.matched[0] + '”.',
    source: ''
  };
  const handle = yt ? 'MrBeast' : 'cristiano';
  if (own === handle.toLowerCase()) return null;
  return {handle, url: profile + handle,
    reason: (posts.length ? 'No close topic match. ' : 'No synced posts. ') +
      (yt ? 'YouTube subscriber leader, vidIQ, December 2026.' : 'Most followed individual on Instagram, Guinness World Records, February 2024.'),
    source: yt ? 'https://vidiq.com/youtube-stats/top/10/' : 'https://www.guinnessworldrecords.com/world-records/397515-most-followers-on-instagram',
    action: yt ? 'Study how a challenge is introduced. Try a small challenge with a clear finish line.'
      : 'Compare a polished result with a behind-the-scenes moment. Try telling both sides of one project.'};
}
