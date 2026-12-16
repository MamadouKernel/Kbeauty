import { describe, expect, it } from 'vitest';
import { Choosable, coveredBy, linesText, toggleChoice } from './packages';

const CUT: Choosable = { id: 'cut', name: 'Coupe' };
const NAILS: Choosable = { id: 'nails', name: 'Manucure' };
const MASSAGE: Choosable = { id: 'massage', name: 'Massage' };
const PACK: Choosable = {
  id: 'pack',
  name: 'Forfait Beauté',
  package: {
    parts: [
      { id: 'cut', name: 'Coupe' },
      { id: 'nails', name: 'Manucure' },
    ],
    separatePrice: 15000,
  },
};
const ALL = [CUT, NAILS, MASSAGE, PACK];

describe('packages', () => {
  it('replaces the services a package contains when it is chosen, and keeps the others', () => {
    expect(toggleChoice(ALL, ['cut', 'massage'], 'pack')).toEqual(['massage', 'pack']);
  });

  it('unticks a chosen service', () => {
    expect(toggleChoice(ALL, ['pack', 'massage'], 'pack')).toEqual(['massage']);
  });

  it('tells which chosen package already contains a service', () => {
    expect(coveredBy(CUT, [PACK])).toBe('Forfait Beauté');
    expect(coveredBy(MASSAGE, [PACK])).toBeNull();
    expect(coveredBy(CUT, [CUT])).toBeNull();
  });

  it('lists what a package contains in the summary of an appointment', () => {
    expect(
      linesText([
        { name: 'Massage', included: [] },
        { name: 'Forfait Beauté', included: ['Coupe', 'Manucure'] },
      ]),
    ).toBe('Massage, Forfait Beauté (Coupe + Manucure)');
  });
});
