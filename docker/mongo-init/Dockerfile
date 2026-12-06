# Cluster setup image: compiles the TypeScript setup script (strict type check = build step) and runs it.

# ---- build: install all deps, type-check + compile ----
FROM node:22-alpine AS build
WORKDIR /setup
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY tsconfig.json ./
COPY src ./src
RUN npm run build

# ---- runtime: compiled JS + production deps only ----
FROM node:22-alpine
WORKDIR /setup
ENV NODE_ENV=production
COPY package.json package-lock.json ./
RUN npm ci --omit=dev --no-audit --no-fund
COPY --from=build /setup/dist ./dist
USER node
CMD ["node", "dist/init-cluster.js"]
