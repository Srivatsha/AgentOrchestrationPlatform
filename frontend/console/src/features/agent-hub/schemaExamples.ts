/**
 * File: schemaExamples.ts
 * Small embedded example schemas for the agent editor's "Load example" buttons (build-agent-contracts): the two AP-style
 * agents from the invoice-exceptions walkthrough. A Document Extractor reads an invoice and returns its fields; a Validator
 * checks a mapped subject against rules and returns a verdict with findings. They are starting points to edit, not
 * built-in agents. No secrets, no real identifiers.
 */
import type { SchemaTemplate } from '@/shared/schema/SchemaEditor';

/** Input of a Document Extractor: the artifact reference of the document to read (a reference, never the contents). */
export const EXTRACTOR_INPUT: SchemaTemplate = {
  label: 'Document Extractor',
  schema: {
    type: 'object',
    properties: {
      document: { type: 'string', description: 'Artifact reference of the document to read' },
    },
    required: ['document'],
  },
};

/** Output (result) of a Document Extractor: invoice fields. */
export const EXTRACTOR_OUTPUT: SchemaTemplate = {
  label: 'Document Extractor',
  schema: {
    type: 'object',
    properties: {
      vendor: { type: 'string', description: 'Vendor name as printed on the invoice' },
      invoiceNumber: { type: 'string' },
      poNumber: { type: 'string', description: 'Purchase order number, when the invoice shows one' },
      currency: { type: 'string', description: 'Three-letter currency code' },
      lines: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            description: { type: 'string' },
            quantity: { type: 'number' },
            unitPrice: { type: 'number' },
            amount: { type: 'number' },
          },
          required: ['description', 'amount'],
        },
      },
      subtotal: { type: 'number' },
      tax: { type: 'number' },
      total: { type: 'number' },
    },
    required: ['vendor', 'invoiceNumber', 'currency', 'lines', 'total'],
  },
};

/** Input of a Validator: the subject to check and the rules to check it against. */
export const VALIDATOR_INPUT: SchemaTemplate = {
  label: 'Validator',
  schema: {
    type: 'object',
    properties: {
      subject: {
        type: 'object',
        description: 'The record to check',
        properties: {
          vendor: { type: 'string' },
          total: { type: 'number' },
        },
      },
      rules: { type: 'array', items: { type: 'string' }, description: 'Plain-language rules to check the subject against' },
    },
    required: ['subject', 'rules'],
  },
};

/** Output (result) of a Validator: a verdict and the findings behind it. */
export const VALIDATOR_OUTPUT: SchemaTemplate = {
  label: 'Validator',
  schema: {
    type: 'object',
    properties: {
      verdict: { type: 'string', enum: ['pass', 'review', 'fail'], description: 'The overall result of the checks' },
      findings: {
        type: 'array',
        items: {
          type: 'object',
          properties: {
            rule: { type: 'string' },
            severity: { type: 'string' },
            message: { type: 'string' },
          },
          required: ['rule', 'message'],
        },
      },
    },
    required: ['verdict', 'findings'],
  },
};
