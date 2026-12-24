import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';
import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';
import { defineConfig } from 'vite';

export default defineConfig({
	plugins: [
		sveltekit({
			preprocess: vitePreprocess({ script: true }),
			alias: { $lib: 'src/lib' },
			adapter: adapter({
				pages: 'build',
				assets: 'build',
				fallback: 'index.html',
				precompress: true,
				strict: true
			})
		})
	],
	build: {
		// Photo frames often run an old WebView, so do not follow Vite's rising default.
		target: ['chrome107', 'edge107', 'firefox104', 'safari16']
	},
	server: {
		proxy: {
			'/api': 'http://localhost:5217',
			'/static': 'http://localhost:5217'
		}
	}
});
