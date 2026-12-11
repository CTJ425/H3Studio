# Stage 1: build the Vue 3 + TS + Vite + shadcn-vue app
FROM node:22-alpine AS build
WORKDIR /app
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# Stage 2: nginx serves the built files, proxies /API/ and /View/ to SwarmUI and /llm/ to llama.cpp
FROM nginx:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
# Templates are filled with environment variables at start and written to /etc/nginx/ (keeps the API key out of the image)
COPY llm_proxy.conf.template /etc/nginx/templates/llm_proxy.conf.template
ENV NGINX_ENVSUBST_FILTER=^LLM_ NGINX_ENVSUBST_OUTPUT_DIR=/etc/nginx
COPY --from=build /app/dist /usr/share/nginx/html
