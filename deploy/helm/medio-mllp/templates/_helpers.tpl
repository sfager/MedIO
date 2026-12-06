{{- define "medio-mllp.name" -}}
{{- .Chart.Name -}}
{{- end -}}

{{- define "medio-mllp.fullname" -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "medio-mllp.labels" -}}
app.kubernetes.io/name: {{ include "medio-mllp.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end -}}

{{- define "medio-mllp.selectorLabels" -}}
app.kubernetes.io/name: {{ include "medio-mllp.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}
