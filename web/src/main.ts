import { createApp } from 'vue';
import App from './App.vue';
import { installErrorLogging } from './error-log';
import { i18n } from './i18n';
import 'driver.js/dist/driver.css';
import './styles/globals.css';

const app = createApp(App).use(i18n);
installErrorLogging(app);
app.mount('#app');
