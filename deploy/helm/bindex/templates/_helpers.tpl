{{/* Base name for every object: <release>-bindex, unless the release already contains "bindex". */}}
{{- define "bindex.fullname" -}}
{{- if contains "bindex" .Release.Name -}}
{{- .Release.Name | trunc 50 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-bindex" .Release.Name | trunc 50 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}

{{- define "bindex.labels" -}}
app.kubernetes.io/name: bindex
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version }}
{{- end -}}

{{- define "bindex.selector" -}}
app.kubernetes.io/name: bindex
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "bindex.image" -}}
{{- $tag := default .root.Chart.AppVersion .root.Values.image.tag -}}
{{- printf "%s/%s/bindex-%s:%s" .root.Values.image.registry .root.Values.image.owner .component $tag -}}
{{- end -}}

{{- define "bindex.dbSecretName" -}}
{{- if .Values.database.existingSecret -}}
{{- .Values.database.existingSecret -}}
{{- else -}}
{{- printf "%s-db" (include "bindex.fullname" .) -}}
{{- end -}}
{{- end -}}

{{- define "bindex.dbHost" -}}
{{- if .Values.database.host -}}
{{- .Values.database.host -}}
{{- else -}}
{{- printf "%s-postgres" (include "bindex.fullname" .) -}}
{{- end -}}
{{- end -}}

{{/* Environment shared by the API and the worker. */}}
{{- define "bindex.commonEnv" -}}
- name: ConnectionStrings__Bindex
  valueFrom:
    secretKeyRef:
      name: {{ include "bindex.dbSecretName" . }}
      key: {{ .Values.database.existingSecretKey }}
{{- range $section, $settings := .Values.config }}
{{- range $key, $value := $settings }}
{{- if ne (toString $value) "" }}
- name: {{ printf "Bindex__%s__%s" $section $key }}
  value: {{ $value | toString | quote }}
{{- end }}
{{- end }}
{{- end }}
{{- if .Values.auditRetention.retentionDays }}
- name: Bindex__AuditRetention__RetentionDays
  value: {{ .Values.auditRetention.retentionDays | toString | quote }}
- name: Bindex__AuditRetention__ArchiveDirectory
  value: /var/lib/bindex/audit-archive
{{- end }}
{{- end -}}

{{/* Source connection strings, as Sources__<name> variables. */}}
{{- define "bindex.envFrom" -}}
{{- if .Values.sources }}
envFrom:
  - secretRef:
      name: {{ include "bindex.fullname" . }}-sources
{{- end }}
{{- end -}}
