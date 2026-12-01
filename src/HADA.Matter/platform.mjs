// Imported before the rest of matter.js: what it would do by itself in a Node.js process and must not here. It is
// told everything by the service, has no files of its own, and is ended by the service.
import { config } from "@matter/nodejs/config";

config.loadProcessArgv = false;
config.loadProcessEnv = false;
config.loadConfigFile = false;
config.initializeStorage = false;
config.installFilesystem = false;
config.trapProcessSignals = false;

// It looks for a configuration there in any case, and there is none. Anywhere else it may not even look.
config.defaultStoragePath = import.meta.dirname;
