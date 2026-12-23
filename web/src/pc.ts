import { createContext, useContext } from 'react';
import { connect, type Pc } from './api';

/** The PC whose page this is. */
export const PcHere = createContext<Pc>(connect(''));
export const usePc = () => useContext(PcHere);
