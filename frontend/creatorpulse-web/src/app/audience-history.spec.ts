import {expect,it} from 'vitest';
import {recordVisit,trendLine} from './audience-history';

it('requires three distinct times and keeps flat, zero-valued histories valid',()=>{
  const rows=[1,2,3].map(at=>({at,value:0}));
  expect(trendLine(rows.slice(1),'sample')).toBeNull();
  expect(trendLine(rows,'sample')?.points).toBe('2.0,14.0 50.0,14.0 98.0,14.0');
});
it('separates account groups and skips repeated unchanged counts',()=>{
  const key='cp-visit-test';
  localStorage.removeItem(key);
  expect(recordVisit(key,'group1',0)).toHaveLength(1);
  expect(recordVisit(key,'group1',0)).toHaveLength(1);
  expect(recordVisit(key,'group1',7)).toHaveLength(2);
  expect(recordVisit(key,'group2',3)).toHaveLength(1);
  localStorage.removeItem(key);
});
