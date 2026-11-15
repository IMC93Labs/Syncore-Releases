'use strict';
console.log=(...args)=>process.stderr.write(args.join(' ')+'\n');
require('./server')(require('./engine').createEngine());
