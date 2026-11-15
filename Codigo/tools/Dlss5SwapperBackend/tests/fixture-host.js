'use strict';
const f = require('./fixture')();
const dispatch = async (method, args) => method === 'FixtureLocation' ? { gameDir: f.gameDir } : f.engine(method, args);
process.on('exit', () => f.clean());
require('../server')(dispatch);
